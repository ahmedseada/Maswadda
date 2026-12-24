using Idrak.Abstraction.Data;
using Idrak.Imaging;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>
/// Model-free image and font tools on <c>Idrak.Imaging</c>: the dark-theme smart invert (S-E1), Arabic/English text
/// stickers (S-E2) and font file previews (S-E3). Originals are never changed.
/// </summary>
public sealed class IdrakImageToolsService : IImageSmartInvertPort, ITextStickerPort, IFontPreviewPort
{
    private const string ArabicSample = "أبجد هوز حطي كلمن سعفص قرشت ثخذ ضظغ — ٠١٢٣٤٥٦٧٨٩";
    private const string LatinSample = "The quick brown fox jumps over the lazy dog — 0123456789";

    private static readonly string[] FontExtensions = [".ttf", ".otf", ".ttc", ".otc"];

    /// <summary>Sample letters per writing system: a face "covers" a script when it has a glyph for all of them.</summary>
    private static readonly (string Script, int[] Letters)[] ScriptSamples =
    [
        ("Latin", ['A', 'g', 'z']),
        ("Arabic", [0x0628, 0x0639, 0x0647, 0x064A]),
        ("Hebrew", [0x05D0, 0x05E9]),
        ("Cyrillic", [0x0416, 0x044F]),
        ("Greek", [0x03A9, 0x03BB]),
        ("Armenian", [0x0531]),
        ("Georgian", [0x10D0]),
        ("Devanagari", [0x0915, 0x093F]),
        ("Bengali", [0x0995]),
        ("Thai", [0x0E01]),
        ("Han (CJK)", [0x4E2D, 0x6587]),
        ("Hiragana/Katakana", [0x3042, 0x30A2]),
        ("Hangul", [0xD55C]),
    ];

    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakImageToolsService> _logger;

    public IdrakImageToolsService(IOperationTracker operations, ILogger<IdrakImageToolsService> logger)
    {
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ---- S-E1: dark-theme smart invert ------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<AiResult<ImageInvertAnalysis>> AnalyzeAsync(string imagePath, CancellationToken ct = default) =>
        Task.Run(() => IdrakExtrasOperation.Run(_logger, "Image analysis", () =>
        {
            IdrakExtrasOperation.RequireFile(imagePath, "Image file");
            ImageData image = PillowImageOps.ScaleDown(ImageFileFormats.Decode(File.ReadAllBytes(imagePath)), 512, 512);
            return Analyze(image);
        }), ct);

    /// <inheritdoc />
    public Task<AiResult<byte[]>> RenderInvertedAsync(string imagePath, int maxDimension = 2048, CancellationToken ct = default) =>
        IdrakExtrasOperation.RunAsync(_operations, _logger, "Smart invert", Path.GetFileName(imagePath), (op, token) =>
        {
            IdrakExtrasOperation.RequireFile(imagePath, "Image file");
            int cap = Math.Clamp(maxDimension, 64, 8192);
            ImageData image = ImageFileFormats.Decode(File.ReadAllBytes(imagePath));
            if (image.Width > cap || image.Height > cap)
            {
                image = PillowImageOps.ScaleDown(image, cap, cap);
            }

            token.ThrowIfCancellationRequested();
            return ImageFileFormats.EncoderNamed("png").Encode(SmartInvert(image));
        }, ct);

    /// <summary>Brightness and colour statistics deciding whether the invert suits the image.</summary>
    internal static ImageInvertAnalysis Analyze(ImageData image)
    {
        float[] pixels = image.Pixels;
        int plane = image.Width * image.Height;
        if (plane == 0)
        {
            return new ImageInvertAnalysis(false, 0, 0, 0);
        }

        double luminanceSum = 0, saturationSum = 0;
        int light = 0;
        for (int i = 0; i < plane; i++)
        {
            float r = pixels[i];
            float g = image.Channels >= 3 ? pixels[plane + i] : r;
            float b = image.Channels >= 3 ? pixels[(2 * plane) + i] : r;
            double luminance = (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
            float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
            luminanceSum += luminance;
            saturationSum += max <= 0 ? 0 : (max - min) / max;
            if (luminance > 0.8)
            {
                light++;
            }
        }

        double mean = luminanceSum / plane;
        double lightShare = (double)light / plane;
        double saturation = saturationSum / plane;
        bool lineArt = mean > 0.7 && lightShare > 0.6 && saturation < 0.25;
        return new ImageInvertAnalysis(lineArt, mean, lightShare, saturation);
    }

    /// <summary>
    /// Inverts brightness but keeps hues: Idrak's <see cref="PillowImageOps.Invert"/> then a 180° hue turn (so a red
    /// marker stays red on the dark page), then autocontrast with the tone kept.
    /// </summary>
    internal static ImageData SmartInvert(ImageData image)
    {
        ImageData inverted = PillowImageOps.Invert(image);
        if (inverted.Channels >= 3)
        {
            float[] p = inverted.Pixels;
            int plane = inverted.Width * inverted.Height;
            for (int i = 0; i < plane; i++)
            {
                (p[i], p[plane + i], p[(2 * plane) + i]) = RotateHue180(p[i], p[plane + i], p[(2 * plane) + i]);
            }

            inverted = new ImageData(p, inverted.Channels, inverted.Height, inverted.Width);
        }

        return PillowImageOps.Autocontrast(inverted, cutoffLow: 0.5, cutoffHigh: 0.5, preserveTone: true);
    }

    /// <summary>A 180° hue rotation at constant lightness (HSL): the colour's complement around its own grey.</summary>
    internal static (float R, float G, float B) RotateHue180(float r, float g, float b)
    {
        float max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        float sum = max + min;
        return (sum - r, sum - g, sum - b);
    }

    // ---- S-E2: text sticker -----------------------------------------------------------------------------------

    /// <inheritdoc />
    public Task<AiResult<TextStickerImage>> RenderAsync(TextStickerRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return IdrakExtrasOperation.RunAsync(_operations, _logger, "Text sticker", null, (op, token) =>
        {
            if (string.IsNullOrWhiteSpace(request.Text))
            {
                throw new ArgumentException("The sticker text is empty.");
            }

            (IFontFace font, IReadOnlyList<IFontFace> fallbacks) = ResolveFonts(request.FontPath);
            (byte[] png, int width, int height) = IdrakTextImage.Render(
                request.Text,
                font,
                fallbacks,
                request.FontSize,
                IdrakTextImage.ParseHex(request.TextColorHex, (0.12f, 0.12f, 0.12f)),
                request.BackgroundHex is null ? null : IdrakTextImage.ParseHex(request.BackgroundHex, (1f, 1f, 1f)),
                request.MaxWidth,
                request.Padding,
                request.RightToLeft);
            return new TextStickerImage(png, width, height);
        }, ct);
    }

    private (IFontFace Font, IReadOnlyList<IFontFace> Fallbacks) ResolveFonts(string? fontPath)
    {
        IReadOnlyList<IFontFace> system = IdrakSystemFonts.Faces(_logger);
        if (!string.IsNullOrWhiteSpace(fontPath))
        {
            IdrakExtrasOperation.RequireFile(fontPath, "Font file");
            IFontFace chosen = FontFiles.Read(fontPath)[0];
            return (chosen, system);
        }

        return system.Count > 0
            ? (system[0], system.Skip(1).ToList())
            : throw new InvalidOperationException("No system font with Arabic support was found (Tahoma, Arial, Segoe UI).");
    }

    // ---- S-E3: font preview -----------------------------------------------------------------------------------

    /// <inheritdoc />
    public bool CanPreview(string path) =>
        !string.IsNullOrWhiteSpace(path) && FontExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public Task<AiResult<FontPreview>> InspectAsync(string fontPath, string? sampleText = null, CancellationToken ct = default) =>
        IdrakExtrasOperation.RunAsync(_operations, _logger, "Font preview", Path.GetFileName(fontPath), (op, token) =>
        {
            IdrakExtrasOperation.RequireFile(fontPath, "Font file");
            IReadOnlyList<IFontFace> faces = FontFiles.Read(fontPath);
            if (faces.Count == 0)
            {
                throw new NotSupportedException("The file holds no font faces Idrak can read.");
            }

            List<FontFaceSummary> summaries = faces.Select(Summarize).ToList();
            FontFaceSummary first = summaries[0];
            string sample = sampleText ?? string.Join("\n",
                new[]
                {
                    first.CoveredScripts.Contains("Arabic") ? ArabicSample : null,
                    first.CoveredScripts.Contains("Latin") || !first.CoveredScripts.Contains("Arabic") ? LatinSample : null,
                }.Where(s => s is not null));

            token.ThrowIfCancellationRequested();
            (byte[] png, int width, int height) = IdrakTextImage.Render(
                sample, faces[0], [], 40, (0.1f, 0.1f, 0.1f), (1f, 1f, 1f), 1400, 24, rightToLeft: null, lineSpacing: 1.35f);
            return new FontPreview(summaries, png, width, height);
        }, ct);

    internal static FontFaceSummary Summarize(IFontFace face)
    {
        List<string> covered = ScriptSamples
            .Where(s => s.Letters.All(cp => face.Glyph(cp) != 0))
            .Select(s => s.Script)
            .ToList();
        IReadOnlyList<string> tags = OpenTypeScriptTags(face);

        string mainScript = covered.Contains("Arabic") && tags.Contains("arab") ? "arab"
            : tags.Contains("latn") ? "latn"
            : tags.FirstOrDefault() ?? "DFLT";
        List<string> features = [];
        try
        {
            (IReadOnlyList<string> substitution, IReadOnlyList<string> positioning) = OpenTypeFeatures.Of(face, mainScript);
            features = substitution.Concat(positioning).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException or InvalidDataException)
        {
            // A font without layout tables has no features to list.
        }

        return new FontFaceSummary(
            face.Family,
            face.Style,
            face.Format,
            face.GlyphCount,
            face.Metrics.UnitsPerEm,
            covered,
            tags,
            features);
    }

    /// <summary>The script tags of the GSUB and GPOS ScriptLists (OpenType spec: header, ScriptList offset at byte 4).</summary>
    internal static IReadOnlyList<string> OpenTypeScriptTags(IFontFace face)
    {
        var tags = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string table in new[] { "GSUB", "GPOS" })
        {
            ReadOnlySpan<byte> data = face.Table(table).Span;
            if (data.Length < 10)
            {
                continue;
            }

            int scriptList = (data[4] << 8) | data[5];
            if (scriptList <= 0 || scriptList + 2 > data.Length)
            {
                continue;
            }

            int count = (data[scriptList] << 8) | data[scriptList + 1];
            for (int i = 0; i < count; i++)
            {
                int record = scriptList + 2 + (i * 6);
                if (record + 4 > data.Length)
                {
                    break;
                }

                string tag = System.Text.Encoding.ASCII.GetString(data.Slice(record, 4)).TrimEnd();
                if (tag.Length > 0)
                {
                    tags.Add(tag);
                }
            }
        }

        return tags.ToList();
    }
}
