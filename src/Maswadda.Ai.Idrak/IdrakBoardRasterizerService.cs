using System.Globalization;
using Idrak.Abstraction.Data;
using Idrak.Imaging;
using Idrak.Imaging.Shaping;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Headless pure-C# Arabic/Bidi high-DPI board rasterizer (L2.12) and skeuomorphic paper study-sheet
/// exporter (L2.13) powered by <c>Idrak.Imaging</c> (<see cref="TextLayout"/>, <see cref="Bidi"/>,
/// <see cref="CoverageRasterizer"/>, <see cref="FontFormats"/>, and <see cref="ImageTransforms"/> paper effects).
/// </summary>
public sealed class IdrakBoardRasterizerService : IBoardRasterExportPort
{
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakBoardRasterizerService> _logger;
    private readonly Lock _fontGate = new();
    private IFontFace? _primaryFont;
    private IReadOnlyList<IFontFace>? _fallbackFonts;

    public IdrakBoardRasterizerService(
        IOperationTracker operations,
        ILogger<IdrakBoardRasterizerService> logger)
    {
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AiResult<byte[]>> RasterizeBoardAsync(
        IReadOnlyList<BoardRasterCard> cards,
        IReadOnlyList<BoardRasterEdge> edges,
        BoardRasterExportOptions options,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cards);
        ArgumentNullException.ThrowIfNull(edges);
        ArgumentNullException.ThrowIfNull(options);

        using IOperationHandle op = _operations.Begin("Rasterize Board / Study Sheet", $"{options.PaperStyle} ({options.Dpi} DPI)", 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            byte[] png = await Task.Run(() => RenderBoardCore(cards, edges, options, ct), ct).ConfigureAwait(false);
            op.Complete($"Rendered {png.LongLength / 1024.0:F0} KB PNG");
            return AiResult<byte[]>.Ok(png);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Rasterization cancelled");
            return AiResult<byte[]>.Fail("Board rasterization was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak RasterizeBoardAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<byte[]>.Fail($"Board rasterization failed: {ex.Message}");
        }
    }

    private byte[] RenderBoardCore(
        IReadOnlyList<BoardRasterCard> cards,
        IReadOnlyList<BoardRasterEdge> edges,
        BoardRasterExportOptions options,
        CancellationToken ct)
    {
        (IFontFace? primaryFont, IReadOnlyList<IFontFace> fallbacks) = EnsureFontsLoaded();
        IOutlineRasterizer rasterizer = OutlineRasterizers.Get(OutlineRasterizers.Coverage);

        int width = Math.Clamp(options.Width, 600, 4096);
        int height = Math.Clamp(options.Height, 450, 4096);
        float dpiScale = Math.Clamp(options.Dpi / 96f, 0.75f, 3.0f);

        // Compute world bounding box from cards & edges so the entire board fits cleanly with padding.
        (double minX, double minY, double scale, double padX, double padY) = ComputeWorldTransform(cards, edges, width, height);

        // Start with paper/theme background RGB planes.
        int plane = width * height;
        float[] r = new float[plane];
        float[] g = new float[plane];
        float[] b = new float[plane];

        (float bgR, float bgG, float bgB) = GetBackgroundColor(options);
        Array.Fill(r, bgR);
        Array.Fill(g, bgG);
        Array.Fill(b, bgB);

        // Apply skeuomorphic paper texture before drawing cards/text for crisp foreground readability (L2.13).
        if (options.PaperStyle != StudySheetPaperStyle.Clean)
        {
            ApplyPaperStyle(r, g, b, width, height, options.PaperStyle, options.Seed);
        }

        // How much of each pixel the shape or text being drawn covers.
        float[] coverage = new float[plane];

        // Draw edges behind cards.
        (float edgeR, float edgeG, float edgeB) = options.DarkTheme ? (0.58f, 0.65f, 0.78f) : (0.28f, 0.35f, 0.48f);
        foreach (BoardRasterEdge edge in edges)
        {
            ct.ThrowIfCancellationRequested();
            float x1 = (float)((edge.X1 - minX) * scale + padX);
            float y1 = (float)((edge.Y1 - minY) * scale + padY);
            float x2 = (float)((edge.X2 - minX) * scale + padX);
            float y2 = (float)((edge.Y2 - minY) * scale + padY);
            DrawShape(r, g, b, width, height, rasterizer, coverage, Arrow(x1, y1, x2, y2, Math.Max(1.5f, 1.8f * (float)scale), edge.IsDashed), edgeR, edgeG, edgeB);

            if (!string.IsNullOrWhiteSpace(edge.Label) && primaryFont is not null)
            {
                float lx = (x1 + x2) * 0.5f - 45f;
                float ly = (y1 + y2) * 0.5f - 10f;
                DrawTextBlock(r, g, b, width, height, rasterizer, primaryFont, fallbacks, edge.Label!, 11f * dpiScale, 120f, lx, ly, edgeR, edgeG, edgeB, rightToLeft: null, coverage);
            }
        }

        // Draw each card + UAX #9 shaped Arabic/Latin text.
        foreach (BoardRasterCard card in cards)
        {
            ct.ThrowIfCancellationRequested();
            float cx = (float)((card.X - minX) * scale + padX);
            float cy = (float)((card.Y - minY) * scale + padY);
            float cw = Math.Max(40f, (float)(card.Width * scale));
            float ch = Math.Max(28f, (float)(card.Height * scale));

            (float cardR, float cardG, float cardB) = ParseHexOrDefault(card.BackgroundHex, options.DarkTheme ? (0.14f, 0.16f, 0.22f) : (1f, 1f, 1f));
            (float borderR, float borderG, float borderB) = ParseHexOrDefault(card.BorderHex ?? card.AccentHex, options.DarkTheme ? (0.35f, 0.45f, 0.65f) : (0.72f, 0.78f, 0.86f));
            (float accentR, float accentG, float accentB) = ParseHexOrDefault(card.AccentHex, (0.23f, 0.51f, 0.96f));
            (float textR, float textG, float textB) = options.DarkTheme && card.BackgroundHex is null
                ? (0.94f, 0.96f, 0.99f)
                : (0.10f, 0.13f, 0.19f);

            // Card fill & border + left/top accent stripe.
            DrawShape(r, g, b, width, height, rasterizer, coverage, Rect(cx, cy, cw, ch), cardR, cardG, cardB, alpha: 0.95f);
            DrawShape(r, g, b, width, height, rasterizer, coverage, Border(cx, cy, cw, ch, Math.Max(1.5f, 1.5f * (float)scale)), borderR, borderG, borderB);
            DrawShape(r, g, b, width, height, rasterizer, coverage, Rect(cx, cy, cw, Math.Max(4f, 5f * (float)scale)), accentR, accentG, accentB);

            if (primaryFont is not null)
            {
                float pad = Math.Max(8f, 12f * (float)scale);
                float innerW = Math.Max(20f, cw - pad * 2);
                float titleSize = Math.Clamp(14f * (float)scale * (dpiScale * 0.75f), 11f, 28f);
                float bodySize = Math.Clamp(12f * (float)scale * (dpiScale * 0.75f), 10f, 22f);

                bool? rtlTitle = card.IsRtl || ContainsArabic(card.Title) ? true : null;
                float bodyOffsetY = DrawTextBlock(
                    r, g, b, width, height, rasterizer, primaryFont, fallbacks,
                    card.Title, titleSize, innerW, cx + pad, cy + pad + 4f,
                    textR, textG, textB, rtlTitle, coverage);

                if (!string.IsNullOrWhiteSpace(card.Body))
                {
                    bool? rtlBody = card.IsRtl || ContainsArabic(card.Body) ? true : null;
                    _ = DrawTextBlock(
                        r, g, b, width, height, rasterizer, primaryFont, fallbacks,
                        card.Body, bodySize, innerW, cx + pad, cy + pad + 8f + bodyOffsetY,
                        textR, textG, textB, rtlBody, coverage, maxHeight: Math.Max(18f, ch - bodyOffsetY - pad * 2));
                }
            }
        }

        // Optional study-sheet header rendered at top.
        if (!string.IsNullOrWhiteSpace(options.HeaderTitle) && primaryFont is not null)
        {
            (float hr, float hg, float hb) = options.DarkTheme ? (0.85f, 0.9f, 0.98f) : (0.12f, 0.16f, 0.24f);
            bool? rtlHeader = ContainsArabic(options.HeaderTitle) ? true : null;
            DrawTextBlock(r, g, b, width, height, rasterizer, primaryFont, fallbacks,
                options.HeaderTitle!, 18f * dpiScale, width - 64f, 32f, 18f, hr, hg, hb, rtlHeader, coverage);
        }

        float[] planes = new float[3 * plane];
        Array.Copy(r, 0, planes, 0, plane);
        Array.Copy(g, 0, planes, plane, plane);
        Array.Copy(b, 0, planes, 2 * plane, plane);

        var imageData = new ImageData(planes, 3, height, width);
        return ImageEncoders.Get("png").Encode(imageData);
    }

    private void ApplyPaperStyle(float[] r, float[] g, float[] b, int w, int h, StudySheetPaperStyle style, int seed)
    {
        int plane = w * h;
        float[] combined = new float[3 * plane];
        Array.Copy(r, 0, combined, 0, plane);
        Array.Copy(g, 0, combined, plane, plane);
        Array.Copy(b, 0, combined, 2 * plane, plane);

        var source = new ImageData(combined, 3, h, w);
        string pipelineSpec = style switch
        {
            StudySheetPaperStyle.Lined => $"lined=0.55,seed={seed}",
            StudySheetPaperStyle.Grid => $"grid=0.45,seed={seed}",
            StudySheetPaperStyle.Sticky => $"tint=0.25:color=fef3c7,dogear=0.05,seed={seed}",
            StudySheetPaperStyle.Archive => $"tint=0.35:color=f2e6c4,recycled=0.25,guilloche=0.2,seed={seed}",
            _ => string.Empty
        };

        if (string.IsNullOrEmpty(pipelineSpec))
        {
            return;
        }

        // Convert colon options in tint to comma format accepted by ImageTransformPipeline.
        pipelineSpec = pipelineSpec.Replace(":color=", ",color=", StringComparison.Ordinal);
        try
        {
            ImageData transformed = ImageTransformPipeline.Parse(pipelineSpec).Apply(source);
            float[] px = transformed.Pixels;
            Array.Copy(px, 0, r, 0, plane);
            Array.Copy(px, plane, g, 0, plane);
            Array.Copy(px, 2 * plane, b, 0, plane);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "PaperEffects pipeline '{Spec}' failed; exporting on a clean background.", pipelineSpec);
        }
    }

    private static float DrawTextBlock(
        float[] r, float[] g, float[] b,
        int canvasW, int canvasH,
        IOutlineRasterizer rasterizer,
        IFontFace primaryFont,
        IReadOnlyList<IFontFace> fallbacks,
        string text,
        float fontSize,
        float maxWidth,
        float originX,
        float originY,
        float inkR,
        float inkG,
        float inkB,
        bool? rightToLeft,
        float[] coverage,
        float maxHeight = float.PositiveInfinity)
    {
        var style = new TextStyle(primaryFont, fontSize)
        {
            Fallbacks = fallbacks,
            LineSpacing = 1.15f,
            Language = rightToLeft == true ? "ar" : null
        };

        TextAlignment align = rightToLeft == true ? TextAlignment.Start : TextAlignment.Left;
        TextBlock block = TextLayout.Layout(text, style, maxWidth, align, rightToLeft);

        Array.Clear(coverage);

        foreach (TextLine line in block.Lines)
        {
            if (line.Baseline > maxHeight)
            {
                break;
            }

            foreach (PlacedGlyph glyph in line.Glyphs)
            {
                GlyphOutline outline = glyph.Font.Outline(glyph.Glyph);
                if (!outline.IsEmpty)
                {
                    rasterizer.Fill(outline, glyph.Scale, originX + glyph.X, originY + glyph.Y, coverage, canvasW, canvasH);
                }
            }
        }

        // Composite coverage onto RGB planes.
        int xStart = Math.Max(0, (int)MathF.Floor(originX) - 2);
        int xEnd = Math.Min(canvasW, (int)MathF.Ceiling(originX + maxWidth) + 4);
        int yStart = Math.Max(0, (int)MathF.Floor(originY) - 2);
        int yEnd = Math.Min(canvasH, (int)MathF.Ceiling(originY + Math.Min(block.Height + 6, maxHeight + 6)));

        Composite(r, g, b, canvasW, coverage, xStart, yStart, xEnd, yEnd, inkR, inkG, inkB);
        return block.Height;
    }

    private (IFontFace? Primary, IReadOnlyList<IFontFace> Fallbacks) EnsureFontsLoaded()
    {
        if (_primaryFont is not null && _fallbackFonts is not null)
        {
            return (_primaryFont, _fallbackFonts);
        }

        lock (_fontGate)
        {
            IReadOnlyList<IFontFace> loaded = Extras.IdrakSystemFonts.Faces(_logger);
            _primaryFont = loaded.FirstOrDefault();
            _fallbackFonts = loaded.Count > 1 ? loaded.Skip(1).ToList() : [];
            return (_primaryFont, _fallbackFonts);
        }
    }

    private static (double MinX, double MinY, double Scale, double PadX, double PadY) ComputeWorldTransform(
        IReadOnlyList<BoardRasterCard> cards,
        IReadOnlyList<BoardRasterEdge> edges,
        int width,
        int height)
    {
        if (cards.Count == 0 && edges.Count == 0)
        {
            return (0, 0, 1.0, 48.0, 48.0);
        }

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

        foreach (BoardRasterCard c in cards)
        {
            minX = Math.Min(minX, c.X);
            minY = Math.Min(minY, c.Y);
            maxX = Math.Max(maxX, c.X + c.Width);
            maxY = Math.Max(maxY, c.Y + c.Height);
        }

        foreach (BoardRasterEdge e in edges)
        {
            minX = Math.Min(minX, Math.Min(e.X1, e.X2));
            minY = Math.Min(minY, Math.Min(e.Y1, e.Y2));
            maxX = Math.Max(maxX, Math.Max(e.X1, e.X2));
            maxY = Math.Max(maxY, Math.Max(e.Y1, e.Y2));
        }

        double worldW = Math.Max(200.0, maxX - minX);
        double worldH = Math.Max(150.0, maxY - minY);
        double margin = 64.0;
        double availW = Math.Max(100.0, width - margin * 2);
        double availH = Math.Max(100.0, height - margin * 2 - 36.0);
        double scale = Math.Min(availW / worldW, availH / worldH);
        double padX = (width - worldW * scale) * 0.5;
        double padY = (height - worldH * scale) * 0.5 + 16.0;
        return (minX, minY, scale, padX, padY);
    }

    private static (float R, float G, float B) GetBackgroundColor(BoardRasterExportOptions options)
    {
        if (options.DarkTheme)
        {
            return (0.09f, 0.11f, 0.16f);
        }

        return options.PaperStyle switch
        {
            StudySheetPaperStyle.Sticky => (0.996f, 0.965f, 0.855f),
            StudySheetPaperStyle.Archive => (0.969f, 0.941f, 0.878f),
            _ => (0.985f, 0.988f, 0.996f)
        };
    }

    private static bool ContainsArabic(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (char c in text)
        {
            if (Bidi.ClassOf(c) is BidiClass.AL or BidiClass.AN)
            {
                return true;
            }
        }

        return false;
    }

    private static (float R, float G, float B) ParseHexOrDefault(string? hex, (float R, float G, float B) fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        string clean = hex.Trim().TrimStart('#');
        if (clean.Length == 8)
        {
            clean = clean[2..];
        }

        if (clean.Length == 6 && int.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
        {
            return (((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);
        }

        return fallback;
    }

    /// <summary>A rectangle.</summary>
    private static GlyphOutline Rect(float x, float y, float w, float h) =>
        Outline([[(x, y), (x + w, y), (x + w, y + h), (x, y + h)]]);

    /// <summary>A rectangle's border: the inner contour runs the other way, so the middle stays empty.</summary>
    private static GlyphOutline Border(float x, float y, float w, float h, float stroke) =>
        Outline(
        [
            [(x, y), (x + w, y), (x + w, y + h), (x, y + h)],
            [(x + stroke, y + stroke), (x + stroke, y + h - stroke), (x + w - stroke, y + h - stroke), (x + w - stroke, y + stroke)]
        ]);

    /// <summary>A connection: its line (10 px dashes when dashed) and the two strokes of its arrow head.</summary>
    private static GlyphOutline Arrow(float x1, float y1, float x2, float y2, float thickness, bool dashed)
    {
        const float dash = 10f;
        const float headSize = 9f;
        const float headSpread = 0.45f;
        var contours = new List<(float X, float Y)[]>();
        float length = MathF.Sqrt(((x2 - x1) * (x2 - x1)) + ((y2 - y1) * (y2 - y1)));
        if (length < 1f)
        {
            return GlyphOutline.Empty;
        }

        float ux = (x2 - x1) / length;
        float uy = (y2 - y1) / length;
        for (float from = 0; from < length; from += dashed ? dash * 2 : length)
        {
            float to = dashed ? Math.Min(from + dash, length) : length;
            contours.Add(Segment(x1 + (ux * from), y1 + (uy * from), x1 + (ux * to), y1 + (uy * to), thickness));
        }

        float angle = MathF.Atan2(uy, ux);
        foreach (float side in (float[])[angle - headSpread, angle + headSpread])
        {
            contours.Add(Segment(x2, y2, x2 - (headSize * MathF.Cos(side)), y2 - (headSize * MathF.Sin(side)), 2f));
        }

        return Outline(contours);
    }

    private static (float X, float Y)[] Segment(float x1, float y1, float x2, float y2, float thickness)
    {
        float length = MathF.Sqrt(((x2 - x1) * (x2 - x1)) + ((y2 - y1) * (y2 - y1)));
        float nx = -(y2 - y1) / length * thickness * 0.5f;
        float ny = (x2 - x1) / length * thickness * 0.5f;
        return [(x1 + nx, y1 + ny), (x2 + nx, y2 + ny), (x2 - nx, y2 - ny), (x1 - nx, y1 - ny)];
    }

    /// <summary>Closed polygons in pixels as an Idrak outline (whose y axis points up).</summary>
    private static GlyphOutline Outline(IReadOnlyList<(float X, float Y)[]> contours)
    {
        var verbs = new List<OutlineVerb>();
        var points = new List<float>();
        foreach ((float X, float Y)[] contour in contours)
        {
            for (int i = 0; i < contour.Length; i++)
            {
                verbs.Add(i == 0 ? OutlineVerb.Move : OutlineVerb.Line);
                points.Add(contour[i].X);
                points.Add(-contour[i].Y);
            }

            verbs.Add(OutlineVerb.Close);
        }

        return new GlyphOutline([.. verbs], [.. points]);
    }

    /// <summary>Fills <paramref name="shape"/> (in pixels) with a colour, through Idrak's rasterizer.</summary>
    private static void DrawShape(float[] r, float[] g, float[] b, int w, int h, IOutlineRasterizer rasterizer, float[] coverage, GlyphOutline shape, float cr, float cg, float cb, float alpha = 1f)
    {
        (float minX, float minY, float maxX, float maxY) = shape.Bounds();
        int x0 = Math.Clamp((int)MathF.Floor(minX), 0, w);
        int x1 = Math.Clamp((int)MathF.Ceiling(maxX), 0, w);
        int y0 = Math.Clamp((int)MathF.Floor(-maxY), 0, h);
        int y1 = Math.Clamp((int)MathF.Ceiling(-minY), 0, h);
        for (int y = y0; y < y1; y++)
        {
            Array.Clear(coverage, (y * w) + x0, x1 - x0);
        }

        rasterizer.Fill(shape, 1f, 0f, 0f, coverage, w, h);
        Composite(r, g, b, w, coverage, x0, y0, x1, y1, cr, cg, cb, alpha);
    }

    /// <summary>Lays a colour over the planes by the coverage of the pixels [x0, x1) × [y0, y1).</summary>
    private static void Composite(float[] r, float[] g, float[] b, int w, float[] coverage, int x0, int y0, int x1, int y1, float cr, float cg, float cb, float alpha = 1f)
    {
        for (int y = y0; y < y1; y++)
        {
            for (int idx = (y * w) + x0; idx < (y * w) + x1; idx++)
            {
                float a = Math.Clamp(coverage[idx], 0f, 1f) * alpha;
                if (a <= 0.001f)
                {
                    continue;
                }

                r[idx] = (r[idx] * (1f - a)) + (cr * a);
                g[idx] = (g[idx] * (1f - a)) + (cg * a);
                b[idx] = (b[idx] * (1f - a)) + (cb * a);
            }
        }
    }
}
