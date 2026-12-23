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

        // Draw edges behind cards.
        (float edgeR, float edgeG, float edgeB) = options.DarkTheme ? (0.58f, 0.65f, 0.78f) : (0.28f, 0.35f, 0.48f);
        foreach (BoardRasterEdge edge in edges)
        {
            ct.ThrowIfCancellationRequested();
            float x1 = (float)((edge.X1 - minX) * scale + padX);
            float y1 = (float)((edge.Y1 - minY) * scale + padY);
            float x2 = (float)((edge.X2 - minX) * scale + padX);
            float y2 = (float)((edge.Y2 - minY) * scale + padY);
            DrawLine(r, g, b, width, height, x1, y1, x2, y2, Math.Max(1.5f, 1.8f * (float)scale), edgeR, edgeG, edgeB, edge.IsDashed);
            DrawArrowHead(r, g, b, width, height, x1, y1, x2, y2, edgeR, edgeG, edgeB);

            if (!string.IsNullOrWhiteSpace(edge.Label) && primaryFont is not null)
            {
                float lx = (x1 + x2) * 0.5f - 45f;
                float ly = (y1 + y2) * 0.5f - 10f;
                DrawTextBlock(r, g, b, width, height, rasterizer, primaryFont, fallbacks, edge.Label!, 11f * dpiScale, 120f, lx, ly, edgeR, edgeG, edgeB, rightToLeft: null);
            }
        }

        // Draw each card + UAX #9 shaped Arabic/Latin text.
        float[] glyphCoverage = new float[plane];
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
            FillRect(r, g, b, width, height, cx, cy, cw, ch, cardR, cardG, cardB, alpha: 0.95f);
            StrokeRect(r, g, b, width, height, cx, cy, cw, ch, Math.Max(1.5f, 1.5f * (float)scale), borderR, borderG, borderB);
            FillRect(r, g, b, width, height, cx, cy, cw, Math.Max(4f, 5f * (float)scale), accentR, accentG, accentB, alpha: 1f);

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
                    textR, textG, textB, rtlTitle, glyphCoverage);

                if (!string.IsNullOrWhiteSpace(card.Body))
                {
                    bool? rtlBody = card.IsRtl || ContainsArabic(card.Body) ? true : null;
                    _ = DrawTextBlock(
                        r, g, b, width, height, rasterizer, primaryFont, fallbacks,
                        card.Body, bodySize, innerW, cx + pad, cy + pad + 8f + bodyOffsetY,
                        textR, textG, textB, rtlBody, glyphCoverage, maxHeight: Math.Max(18f, ch - bodyOffsetY - pad * 2));
                }
            }
        }

        // Optional study-sheet header rendered at top.
        if (!string.IsNullOrWhiteSpace(options.HeaderTitle) && primaryFont is not null)
        {
            (float hr, float hg, float hb) = options.DarkTheme ? (0.85f, 0.9f, 0.98f) : (0.12f, 0.16f, 0.24f);
            bool? rtlHeader = ContainsArabic(options.HeaderTitle) ? true : null;
            DrawTextBlock(r, g, b, width, height, rasterizer, primaryFont, fallbacks,
                options.HeaderTitle!, 18f * dpiScale, width - 64f, 32f, 18f, hr, hg, hb, rtlHeader, glyphCoverage);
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
        float[]? reusableCoverage = null,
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

        float[] coverage = reusableCoverage ?? new float[canvasW * canvasH];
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

        for (int y = yStart; y < yEnd; y++)
        {
            int rowOffset = y * canvasW;
            for (int x = xStart; x < xEnd; x++)
            {
                float a = Math.Clamp(coverage[rowOffset + x], 0f, 1f);
                if (a <= 0.001f)
                {
                    continue;
                }

                int idx = rowOffset + x;
                r[idx] = r[idx] * (1f - a) + inkR * a;
                g[idx] = g[idx] * (1f - a) + inkG * a;
                b[idx] = b[idx] * (1f - a) + inkB * a;
            }
        }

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
            if (_primaryFont is not null && _fallbackFonts is not null)
            {
                return (_primaryFont, _fallbackFonts);
            }

            string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            string[] candidates =
            [
                Path.Combine(fontsDir, "tahoma.ttf"),
                Path.Combine(fontsDir, "arial.ttf"),
                Path.Combine(fontsDir, "segoeui.ttf"),
                Path.Combine(fontsDir, "calibri.ttf"),
                Path.Combine(fontsDir, "DejaVuSans.ttf")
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
                    IReadOnlyList<IFontFace> faces = FontFormats.Read(path);
                    if (faces.Count > 0)
                    {
                        loaded.Add(faces[0]);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Skipping font file {FontPath}.", path);
                }
            }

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

    private static void FillRect(float[] r, float[] g, float[] b, int w, int h, float rx, float ry, float rw, float rh, float cr, float cg, float cb, float alpha)
    {
        int x0 = Math.Clamp((int)MathF.Floor(rx), 0, w);
        int y0 = Math.Clamp((int)MathF.Floor(ry), 0, h);
        int x1 = Math.Clamp((int)MathF.Ceiling(rx + rw), 0, w);
        int y1 = Math.Clamp((int)MathF.Ceiling(ry + rh), 0, h);
        for (int y = y0; y < y1; y++)
        {
            int row = y * w;
            for (int x = x0; x < x1; x++)
            {
                int idx = row + x;
                r[idx] = r[idx] * (1f - alpha) + cr * alpha;
                g[idx] = g[idx] * (1f - alpha) + cg * alpha;
                b[idx] = b[idx] * (1f - alpha) + cb * alpha;
            }
        }
    }

    private static void StrokeRect(float[] r, float[] g, float[] b, int w, int h, float rx, float ry, float rw, float rh, float stroke, float cr, float cg, float cb)
    {
        FillRect(r, g, b, w, h, rx, ry, rw, stroke, cr, cg, cb, 1f);
        FillRect(r, g, b, w, h, rx, ry + rh - stroke, rw, stroke, cr, cg, cb, 1f);
        FillRect(r, g, b, w, h, rx, ry, stroke, rh, cr, cg, cb, 1f);
        FillRect(r, g, b, w, h, rx + rw - stroke, ry, stroke, rh, cr, cg, cb, 1f);
    }

    private static void DrawLine(float[] r, float[] g, float[] b, int w, int h, float x1, float y1, float x2, float y2, float thickness, float cr, float cg, float cb, bool dashed)
    {
        float dx = x2 - x1;
        float dy = y2 - y1;
        float len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 1f)
        {
            return;
        }

        int steps = (int)MathF.Ceiling(len);
        int rad = Math.Max(0, (int)MathF.Round(thickness * 0.5f));
        for (int s = 0; s <= steps; s++)
        {
            if (dashed && (s / 10) % 2 == 1)
            {
                continue;
            }

            float t = (float)s / steps;
            int px = (int)MathF.Round(x1 + dx * t);
            int py = (int)MathF.Round(y1 + dy * t);
            for (int oy = -rad; oy <= rad; oy++)
            {
                int yy = py + oy;
                if ((uint)yy >= (uint)h)
                {
                    continue;
                }

                for (int ox = -rad; ox <= rad; ox++)
                {
                    int xx = px + ox;
                    if ((uint)xx < (uint)w)
                    {
                        int idx = yy * w + xx;
                        r[idx] = cr;
                        g[idx] = cg;
                        b[idx] = cb;
                    }
                }
            }
        }
    }

    private static void DrawArrowHead(float[] r, float[] g, float[] b, int w, int h, float x1, float y1, float x2, float y2, float cr, float cg, float cb)
    {
        float angle = MathF.Atan2(y2 - y1, x2 - x1);
        const float size = 9f;
        const float spread = 0.45f;
        DrawLine(r, g, b, w, h, x2, y2, x2 - size * MathF.Cos(angle - spread), y2 - size * MathF.Sin(angle - spread), 2f, cr, cg, cb, dashed: false);
        DrawLine(r, g, b, w, h, x2, y2, x2 - size * MathF.Cos(angle + spread), y2 - size * MathF.Sin(angle + spread), 2f, cr, cg, cb, dashed: false);
    }
}
