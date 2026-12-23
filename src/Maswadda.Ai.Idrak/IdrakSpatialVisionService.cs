using System.Globalization;
using System.Text.RegularExpressions;
using Idrak.Abstraction.Data;
using Idrak.Abstraction.Generation;
using Idrak.Imaging;
using Idrak.Vision;
using Idrak.Vision.Abstractions;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Idrak.Vision.Plugins.Crnn;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak Level 2 Spatial Vision &amp; Imaging workflows (L2.04–L2.11):
/// interactive line-by-line OCR overlay (projection line segmenter + the tiny CRNN line reader, <see cref="CrnnLineOcr"/>),
/// perspective/skew rectifier, foreground ink isolator (<see cref="Foreground"/> + <see cref="ConnectedComponents"/>),
/// screenshot-to-UI region splitter (<see cref="ModelDetector"/> + <see cref="NonMaxSuppression"/> + <see cref="BoxMatching"/>),
/// pixel-accurate subject cutout (<see cref="ModelSegmenter"/> + alpha mask),
/// handwritten grid/symbol batch classifier (<see cref="RegionClassifier"/> + <see cref="ContentFrame.Extract"/>),
/// image-driven contrast-safe palette harmony (<see cref="ChannelStatistics"/>),
/// and scan shadow cleanup &amp; normalizer (<see cref="ImageTransforms"/> + <see cref="PillowImageOps"/>).
/// </summary>
public sealed partial class IdrakSpatialVisionService : IdrakAiServiceBase, ISpatialVisionWorkflowPort
{
    public IdrakSpatialVisionService(IdrakAiContext ai)
        : base(ai)
    {
    }

    /// <inheritdoc />
    public Task<AiResult<OcrLineOverlayResult>> ExtractInteractiveOcrLinesAsync(string imagePath, CancellationToken ct = default)
    {
        if (!TryValidateImagePath(imagePath, out string? error))
        {
            return Task.FromResult(AiResult<OcrLineOverlayResult>.Fail(error!));
        }

        string fileName = Path.GetFileName(imagePath);
        return RunAsync(AiFeatureId.ImageOcr, fileName, async run =>
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            ImageData image = await Task.Run(() => ImageCodecs.Decode(imagePath), run.Token).ConfigureAwait(false);
            run.Report(30, "Finding text lines");
            PageLines pageLines = await Task.Run(() => CrnnLineOcr.Segment(image), run.Token).ConfigureAwait(false);
            if (pageLines.Lines.Count == 0)
            {
                return AiResult<OcrLineOverlayResult>.Ok(new OcrLineOverlayResult(image.Width, image.Height, pageLines.Skew, [], string.Empty));
            }

            using ModelLease<CrnnRecognizer> lease = await run.LeaseCrnnAsync().ConfigureAwait(false);
            run.Report(60, $"Reading {pageLines.Lines.Count} line(s) with {lease.Name}");
            IReadOnlyList<DetectedOcrLine> lines = await Task.Run(() => CrnnLineOcr.Read(lease.Model, pageLines), run.Token).ConfigureAwait(false);
            return AiResult<OcrLineOverlayResult>.Ok(new OcrLineOverlayResult(
                image.Width,
                image.Height,
                pageLines.Skew,
                lines,
                OcrLineAssembler.FullText(lines)));
        }, ct);
    }

    /// <inheritdoc />
    public async Task<AiResult<byte[]>> RectifyPerspectiveAsync(
        string imagePath,
        CancellationToken ct = default)
    {
        if (!TryValidateImagePath(imagePath, out string? error))
        {
            return AiResult<byte[]>.Fail(error!);
        }

        using IOperationHandle op = Ai.Operations.Begin("Rectify / Deskew Card", Path.GetFileName(imagePath), 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            string mode = "Deskewed & cropped";
            byte[] pngBytes = await Task.Run(() =>
            {
                ImageData image = ImageCodecs.Decode(imagePath);

                // 1. A photographed page/sticky/receipt: find its four corners and undo the perspective.
                (double X, double Y)[]? quad = PerspectiveRectifier.FindPageQuad(image);
                if (quad is not null)
                {
                    mode = "Perspective rectified";
                    return ImageEncoders.Get("png").Encode(PerspectiveRectifier.Rectify(image, quad));
                }

                // 2. A flat scan: straighten the text-line skew and crop to the ink.
                PageLines lines = TextLineSegmenters.Segment(
                    image,
                    new LineSegmentationOptions { MaxSkew = 18.0, SkewStep = 0.25 },
                    TextLineSegmenters.Projection);

                ImageData deskewed = image;
                if (Math.Abs(lines.Skew) >= 0.2)
                {
                    // ScanTransforms "rotate" turns counterclockwise by DEG degrees; apply negative skew to straighten.
                    string deg = (-lines.Skew).ToString("F2", CultureInfo.InvariantCulture);
                    deskewed = ImageTransformPipeline.Parse($"rotate={deg}").Apply(image);
                }

                ForegroundImage fg = Foreground.Extract(deskewed, Polarity.Auto);
                RegionMap map = ConnectedComponents.Find(fg, Connectivity.Eight, minArea: 8);
                if (map.Regions.Count > 0)
                {
                    PixelBox union = map.Regions[0].Box;
                    for (int i = 1; i < map.Regions.Count; i++)
                    {
                        union = union.Union(map.Regions[i].Box);
                    }

                    int pad = Math.Max(8, Math.Min(deskewed.Width, deskewed.Height) / 30);
                    int x0 = Math.Max(0, union.X - pad);
                    int y0 = Math.Max(0, union.Y - pad);
                    int x1 = Math.Min(deskewed.Width, union.Right + pad);
                    int y1 = Math.Min(deskewed.Height, union.Bottom + pad);
                    if (x1 - x0 >= 16 && y1 - y0 >= 16)
                    {
                        deskewed = CropImage(deskewed, new PixelBox(x0, y0, x1 - x0, y1 - y0));
                    }
                }

                return ImageEncoders.Get("png").Encode(deskewed);
            }, ct).ConfigureAwait(false);

            op.Complete(mode);
            return AiResult<byte[]>.Ok(pngBytes);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Deskew cancelled");
            return AiResult<byte[]>.Fail("Perspective rectification was cancelled.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "RectifyPerspectiveAsync failed for {Path}.", imagePath);
            op.Fail(ex.Message, ex);
            return AiResult<byte[]>.Fail($"Perspective rectification failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<byte[]>> IsolateForegroundInkAsync(
        string imagePath,
        CancellationToken ct = default)
    {
        if (!TryValidateImagePath(imagePath, out string? error))
        {
            return AiResult<byte[]>.Fail(error!);
        }

        using IOperationHandle op = Ai.Operations.Begin("Isolate Sketch & Ink", Path.GetFileName(imagePath), 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            byte[] rgbaPng = await Task.Run(() =>
            {
                ImageData image = ImageCodecs.Decode(imagePath);
                ForegroundImage fg = Foreground.Extract(image, Polarity.Auto);
                RegionMap regions = ConnectedComponents.Find(fg, Connectivity.Eight, minArea: 4);

                int w = image.Width;
                int h = image.Height;
                int plane = w * h;
                float[] pixels = image.Pixels;
                ReadOnlySpan<int> labels = regions.Labels;
                ReadOnlySpan<float> fgValues = fg.Values;
                float threshold = fg.Threshold;

                byte[] rgba = new byte[plane * 4];
                for (int i = 0; i < plane; i++)
                {
                    if (labels[i] == 0)
                    {
                        rgba[i * 4 + 3] = 0;
                        continue;
                    }

                    float strength = Math.Clamp((fgValues[i] - threshold) / Math.Max(1e-3f, 1f - threshold), 0.25f, 1f);
                    byte alpha = (byte)Math.Clamp((int)MathF.Round(strength * 255f), 0, 255);
                    byte r = image.Channels == 1
                        ? (byte)Math.Clamp((int)MathF.Round(pixels[i] * 255f), 0, 255)
                        : (byte)Math.Clamp((int)MathF.Round(pixels[i] * 255f), 0, 255);
                    byte g = image.Channels == 1
                        ? r
                        : (byte)Math.Clamp((int)MathF.Round(pixels[plane + i] * 255f), 0, 255);
                    byte b = image.Channels == 1
                        ? r
                        : (byte)Math.Clamp((int)MathF.Round(pixels[2 * plane + i] * 255f), 0, 255);

                    rgba[i * 4] = r;
                    rgba[i * 4 + 1] = g;
                    rgba[i * 4 + 2] = b;
                    rgba[i * 4 + 3] = alpha;
                }

                return TransparentPngCodec.EncodeRgba(w, h, rgba);
            }, ct).ConfigureAwait(false);

            op.Complete("Transparent ink PNG ready");
            return AiResult<byte[]>.Ok(rgbaPng);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Ink isolation cancelled");
            return AiResult<byte[]>.Fail("Ink isolation was cancelled.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "IsolateForegroundInkAsync failed for {Path}.", imagePath);
            op.Fail(ex.Message, ex);
            return AiResult<byte[]>.Fail($"Foreground ink isolation failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<IReadOnlyList<CroppedRegionResult>>> DetectAndCropUiRegionsAsync(
        string imagePath,
        CancellationToken ct = default)
    {
        if (!TryValidateImagePath(imagePath, out string? error))
        {
            return AiResult<IReadOnlyList<CroppedRegionResult>>.Fail(error!);
        }

        using IOperationHandle op = Ai.Operations.Begin("Split UI Regions", Path.GetFileName(imagePath), 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            IReadOnlyList<CroppedRegionResult> results = await Task.Run(() =>
            {
                ImageData image = ImageCodecs.Decode(imagePath);
                DiscoveredIdrakModel? detectorModel = FindLoadableImageModel(Ai.Locator.FindDetectorModel);

                IReadOnlyList<Detection> detections;
                if (detectorModel is not null)
                {
                    using ImageModel loaded = ImageModels.Load(detectorModel.Path);
                    ModelDetector detector = loaded.Detector(new DetectorOptions { MinScore = 0.25f, MaxDetections = 12 });
                    detections = detector.Detect(image);
                }
                else
                {
                    detections = DetectStructuralUiBlocks(image);
                }

                IImageEncoder png = ImageEncoders.Get("png");
                var crops = new List<CroppedRegionResult>(detections.Count);
                for (int i = 0; i < detections.Count; i++)
                {
                    Detection d = detections[i];
                    PixelBox px = d.Box.Clip(image.Width, image.Height).ToPixelBox();
                    if (px.Width < 12 || px.Height < 12)
                    {
                        continue;
                    }

                    ImageData cropped = CropImage(image, px);
                    string label = string.IsNullOrWhiteSpace(d.Label) ? $"Region {i + 1}" : d.Label!;
                    crops.Add(new CroppedRegionResult(label, d.Score, px.X, px.Y, px.Width, px.Height, png.Encode(cropped)));
                }

                return (IReadOnlyList<CroppedRegionResult>)crops;
            }, ct).ConfigureAwait(false);

            op.Complete($"Cropped {results.Count} region(s)");
            return results.Count == 0
                ? AiResult<IReadOnlyList<CroppedRegionResult>>.Fail("No distinct UI regions were detected in the image.")
                : AiResult<IReadOnlyList<CroppedRegionResult>>.Ok(results);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Region split cancelled");
            return AiResult<IReadOnlyList<CroppedRegionResult>>.Fail("UI region splitting was cancelled.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "DetectAndCropUiRegionsAsync failed for {Path}.", imagePath);
            op.Fail(ex.Message, ex);
            return AiResult<IReadOnlyList<CroppedRegionResult>>.Fail($"UI region splitting failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<byte[]>> CutoutSubjectMaskAsync(
        string imagePath,
        CancellationToken ct = default)
    {
        if (!TryValidateImagePath(imagePath, out string? error))
        {
            return AiResult<byte[]>.Fail(error!);
        }

        using IOperationHandle op = Ai.Operations.Begin("Subject Cutout Mask", Path.GetFileName(imagePath), 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            byte[] cutoutPng = await Task.Run(() =>
            {
                ImageData image = ImageCodecs.Decode(imagePath);
                DiscoveredIdrakModel? segModel = FindLoadableImageModel(Ai.Locator.FindSegmenterModel);

                int w = image.Width;
                int h = image.Height;
                int plane = w * h;
                bool[] mask = new bool[plane];

                if (segModel is not null)
                {
                    using ImageModel loaded = ImageModels.Load(segModel.Path);
                    ModelSegmenter segmenter = loaded.Segmenter();
                    SegmentationMask seg = segmenter.Segment(image);
                    ReadOnlySpan<int> labels = seg.Labels;
                    for (int i = 0; i < plane; i++)
                    {
                        mask[i] = labels[i] > 0;
                    }
                }
                else
                {
                    BuildHeuristicSubjectMask(image, mask);
                }

                float[] pixels = image.Pixels;
                byte[] rgba = new byte[plane * 4];
                for (int i = 0; i < plane; i++)
                {
                    byte r = (byte)Math.Clamp((int)MathF.Round(pixels[i] * 255f), 0, 255);
                    byte g = image.Channels == 1 ? r : (byte)Math.Clamp((int)MathF.Round(pixels[plane + i] * 255f), 0, 255);
                    byte b = image.Channels == 1 ? r : (byte)Math.Clamp((int)MathF.Round(pixels[2 * plane + i] * 255f), 0, 255);
                    rgba[i * 4] = r;
                    rgba[i * 4 + 1] = g;
                    rgba[i * 4 + 2] = b;
                    rgba[i * 4 + 3] = mask[i] ? (byte)255 : (byte)0;
                }

                return TransparentPngCodec.EncodeRgba(w, h, rgba);
            }, ct).ConfigureAwait(false);

            op.Complete("Subject cutout ready");
            return AiResult<byte[]>.Ok(cutoutPng);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Cutout cancelled");
            return AiResult<byte[]>.Fail("Subject cutout was cancelled.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "CutoutSubjectMaskAsync failed for {Path}.", imagePath);
            op.Fail(ex.Message, ex);
            return AiResult<byte[]>.Fail($"Subject cutout failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<IReadOnlyList<ClassifiedGridSymbol>>> ClassifyGridAndSymbolsAsync(
        string imagePath,
        CancellationToken ct = default)
    {
        if (!TryValidateImagePath(imagePath, out string? error))
        {
            return AiResult<IReadOnlyList<ClassifiedGridSymbol>>.Fail(error!);
        }

        using IOperationHandle op = Ai.Operations.Begin("Classify Grid & Symbols", Path.GetFileName(imagePath), 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            IReadOnlyList<ClassifiedGridSymbol> items = await Task.Run(() =>
            {
                ImageData image = ImageCodecs.Decode(imagePath);
                DiscoveredIdrakModel? clsModel = FindLoadableImageModel(Ai.Locator.FindClassifierModel);

                if (clsModel is not null)
                {
                    using ImageModel loaded = ImageModels.Load(clsModel.Path);
                    using RegionClassifier classifier = RegionClassifier.For(loaded).Build();
                    RegionPredictions predictions = classifier.Classify(image, new ComponentProposer(Connectivity.Eight, minArea: 12));
                    var list = new List<ClassifiedGridSymbol>(predictions.Count);
                    for (int i = 0; i < predictions.Count; i++)
                    {
                        PixelBox b = predictions.Boxes[i];
                        string lbl = predictions.Label(i);
                        bool isCheck = lbl.Contains("check", StringComparison.OrdinalIgnoreCase)
                            || lbl.Contains("box", StringComparison.OrdinalIgnoreCase);
                        bool isChecked = lbl.Contains("checked", StringComparison.OrdinalIgnoreCase)
                            || lbl.Contains("done", StringComparison.OrdinalIgnoreCase)
                            || lbl == "✓";
                        list.Add(new ClassifiedGridSymbol(i + 1, b.X, b.Y, b.Width, b.Height, lbl, predictions.Confidence(i), isCheck, isChecked));
                    }

                    return (IReadOnlyList<ClassifiedGridSymbol>)list;
                }

                // Pure-.NET zero-allocation ContentFrame.Extract pipeline + geometric symbol classifier.
                ForegroundImage fg = Foreground.Extract(image, Polarity.Auto);
                RegionMap map = ConnectedComponents.Find(fg, Connectivity.Eight, minArea: 10);
                const int FrameSize = 28;
                float[] frameBuffer = new float[FrameSize * FrameSize];
                var symbols = new List<ClassifiedGridSymbol>(Math.Min(64, map.Regions.Count));

                foreach (Region region in map.Regions.Take(64))
                {
                    ContentFrame.Extract(fg, region.Box, frameBuffer, FrameSize, border: 2);
                    (string label, double conf, bool isCheckbox, bool isChecked) = ClassifyFramedGlyph(region.Box, frameBuffer, FrameSize);
                    symbols.Add(new ClassifiedGridSymbol(
                        symbols.Count + 1,
                        region.Box.X,
                        region.Box.Y,
                        region.Box.Width,
                        region.Box.Height,
                        label,
                        conf,
                        isCheckbox,
                        isChecked));
                }

                return (IReadOnlyList<ClassifiedGridSymbol>)symbols;
            }, ct).ConfigureAwait(false);

            op.Complete($"Classified {items.Count} symbol(s)");
            return AiResult<IReadOnlyList<ClassifiedGridSymbol>>.Ok(items);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Classification cancelled");
            return AiResult<IReadOnlyList<ClassifiedGridSymbol>>.Fail("Grid classification was cancelled.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "ClassifyGridAndSymbolsAsync failed for {Path}.", imagePath);
            op.Fail(ex.Message, ex);
            return AiResult<IReadOnlyList<ClassifiedGridSymbol>>.Fail($"Grid classification failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<BoardPaletteHarmony>> SamplePaletteHarmonyAsync(
        string imagePath,
        bool darkSurface = false,
        CancellationToken ct = default)
    {
        if (!TryValidateImagePath(imagePath, out string? error))
        {
            return AiResult<BoardPaletteHarmony>.Fail(error!);
        }

        using IOperationHandle op = Ai.Operations.Begin("Sample Palette Harmony", Path.GetFileName(imagePath), 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            BoardPaletteHarmony harmony = await Task.Run(() =>
            {
                ImageData decoded = ImageCodecs.Decode(imagePath);
                ImageData sample = decoded.Width > 128 || decoded.Height > 128
                    ? PillowImageOps.ScaleDown(decoded, 128, 128, ImageResampling.Box)
                    : decoded;

                BoardPaletteHarmony result = ComputeContrastSafeHarmony(sample, darkSurface);
                return result;
            }, ct).ConfigureAwait(false);

            op.Complete($"Accent {harmony.AccentColorHex}");
            return AiResult<BoardPaletteHarmony>.Ok(harmony);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Palette sampling cancelled");
            return AiResult<BoardPaletteHarmony>.Fail("Palette sampling was cancelled.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "SamplePaletteHarmonyAsync failed for {Path}.", imagePath);
            op.Fail(ex.Message, ex);
            return AiResult<BoardPaletteHarmony>.Fail($"Palette sampling failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<byte[]>> NormalizeScanLightingAsync(
        string imagePath,
        bool darkModeTarget = false,
        CancellationToken ct = default)
    {
        if (!TryValidateImagePath(imagePath, out string? error))
        {
            return AiResult<byte[]>.Fail(error!);
        }

        using IOperationHandle op = Ai.Operations.Begin("Normalize Scan Lighting", Path.GetFileName(imagePath), 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(Logger);
            byte[] png = await Task.Run(() =>
            {
                ImageData image = ImageCodecs.Decode(imagePath);
                ImageData normalized = NormalizeUnevenIllumination(image);
                normalized = PillowImageOps.Autocontrast(normalized, cutoffLow: 1.0, cutoffHigh: 1.0, preserveTone: true);
                normalized = PillowImageOps.UnsharpMask(normalized, radius: 1.4, percent: 130, threshold: 3);

                if (darkModeTarget)
                {
                    normalized = PillowImageOps.Invert(normalized);
                    normalized = PillowImageOps.Contrast(normalized, 1.15);
                }

                return ImageEncoders.Get("png").Encode(normalized);
            }, ct).ConfigureAwait(false);

            op.Complete("Scan normalized");
            return AiResult<byte[]>.Ok(png);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Normalization cancelled");
            return AiResult<byte[]>.Fail("Scan normalization was cancelled.");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "NormalizeScanLightingAsync failed for {Path}.", imagePath);
            op.Fail(ex.Message, ex);
            return AiResult<byte[]>.Fail($"Scan normalization failed: {ex.Message}");
        }
    }

    /// <summary>
    /// The model <paramref name="finder"/> picks, only when AI is on and an Idrak image-model family is registered for its
    /// architecture. Idrak registers none for detectors, segmenters or classifiers (only Idrak.Vision.Plugins' CRNN line
    /// reader), so those workflows use their pure-.NET path unless an app or plug-in registers such a family.
    /// </summary>
    private DiscoveredIdrakModel? FindLoadableImageModel(Func<DiscoveredIdrakModel?> finder)
    {
        if (!Settings.EnableAiFeatures)
        {
            return null;
        }

        DiscoveredIdrakModel? model = finder();
        return model?.Architecture is { } arch && ImageModelFamilies.Find(arch) is not null ? model : null;
    }

    private static IReadOnlyList<Detection> DetectStructuralUiBlocks(ImageData image)
    {
        ForegroundImage fg = Foreground.Extract(image, Polarity.Auto);
        RegionMap map = ConnectedComponents.Find(fg, Connectivity.Eight, minArea: Math.Max(24, (image.Width * image.Height) / 2500));
        if (map.Regions.Count == 0)
        {
            return [];
        }

        // Merge nearby boxes into coherent UI cards/panels using dilated overlap and BoxMatching.
        var boxes = map.Regions
            .Select(r => r.Box.ToBoundingBox())
            .Where(b => b.Width >= 14 && b.Height >= 14)
            .ToList();

        bool merged = true;
        float gap = Math.Max(8f, Math.Min(image.Width, image.Height) * 0.018f);
        while (merged && boxes.Count > 1)
        {
            merged = false;
            for (int i = 0; i < boxes.Count && !merged; i++)
            {
                BoundingBox expanded = new(boxes[i].X - gap, boxes[i].Y - gap, boxes[i].Width + gap * 2, boxes[i].Height + gap * 2);
                for (int j = i + 1; j < boxes.Count; j++)
                {
                    if (expanded.IntersectionArea(boxes[j]) > 0 || BoxMatching.GeneralizedIou(expanded, boxes[j]) > -0.05f && expanded.IntersectionOverUnion(boxes[j]) > 0.01f)
                    {
                        boxes[i] = BoundingBox.FromCorners(
                            Math.Min(boxes[i].X, boxes[j].X),
                            Math.Min(boxes[i].Y, boxes[j].Y),
                            Math.Max(boxes[i].Right, boxes[j].Right),
                            Math.Max(boxes[i].Bottom, boxes[j].Bottom));
                        boxes.RemoveAt(j);
                        merged = true;
                        break;
                    }
                }
            }
        }

        var detections = boxes
            .Where(b => b.Width >= 20 && b.Height >= 20)
            .Select((b, idx) => new Detection(
                b,
                0,
                Math.Clamp(b.Area / Math.Max(1f, image.Width * image.Height) + 0.55f, 0.55f, 0.99f),
                ClassifyUiBoxLabel(b, image.Width, image.Height, idx)))
            .ToList();

        return NonMaxSuppression.Apply(detections, iouThreshold: 0.45f, minScore: 0.2f, perClass: false, maxDetections: 12);
    }

    private static string ClassifyUiBoxLabel(BoundingBox box, int imageW, int imageH, int index)
    {
        float aspect = box.Width / Math.Max(1f, box.Height);
        if (box.Height < imageH * 0.14f && box.Width > imageW * 0.45f)
        {
            return $"Header / Bar {index + 1}";
        }

        if (aspect is >= 0.7f and <= 1.5f && box.Area > imageW * imageH * 0.04f)
        {
            return $"Chart / Card {index + 1}";
        }

        return $"UI Panel {index + 1}";
    }

    private static void BuildHeuristicSubjectMask(ImageData image, bool[] mask)
    {
        ForegroundImage fg = Foreground.Extract(image, Polarity.Auto);
        RegionMap map = ConnectedComponents.Find(fg, Connectivity.Eight, minArea: Math.Max(16, (image.Width * image.Height) / 1000));
        if (map.Regions.Count == 0)
        {
            Array.Fill(mask, true);
            return;
        }

        // Keep components that represent significant non-tiny subject mass (at least 5% of largest region).
        int maxArea = map.Regions.Max(r => r.Area);
        var keptLabels = map.Regions
            .Where(r => r.Area >= Math.Max(16, maxArea * 0.05))
            .Select(r => r.Label)
            .ToHashSet();

        ReadOnlySpan<int> labels = map.Labels;
        for (int i = 0; i < mask.Length; i++)
        {
            mask[i] = keptLabels.Contains(labels[i]);
        }
    }

    private static (string Label, double Confidence, bool IsCheckbox, bool IsChecked) ClassifyFramedGlyph(
        PixelBox box,
        ReadOnlySpan<float> frame28,
        int size)
    {
        // Measure perimeter border density vs interior fill inside the 28x28 ContentFrame output.
        double borderInk = 0;
        int borderCount = 0;
        double centerInk = 0;
        int centerCount = 0;

        for (int y = 2; y < size - 2; y++)
        {
            for (int x = 2; x < size - 2; x++)
            {
                float v = frame28[y * size + x];
                bool isBorderBand = x <= 5 || x >= size - 6 || y <= 5 || y >= size - 6;
                if (isBorderBand)
                {
                    borderInk += v;
                    borderCount++;
                }
                else if (x >= 9 && x <= size - 10 && y >= 9 && y <= size - 10)
                {
                    centerInk += v;
                    centerCount++;
                }
            }
        }

        double borderRatio = borderCount > 0 ? borderInk / borderCount : 0;
        double centerRatio = centerCount > 0 ? centerInk / centerCount : 0;
        double aspect = (double)box.Width / Math.Max(1, box.Height);

        if (aspect is >= 0.72 and <= 1.35 && borderRatio >= 0.35)
        {
            bool isChecked = centerRatio >= 0.22;
            return (isChecked ? "Checked Box [✓]" : "Empty Checkbox [ ]", 0.86, true, isChecked);
        }

        if (aspect > 2.4 && box.Height <= 16)
        {
            return ("Horizontal Rule / Connector", 0.80, false, false);
        }

        if (centerRatio >= 0.25 && borderRatio < 0.28)
        {
            return ("Filled Mark / Digit", 0.78, false, false);
        }

        return ("Handwritten Symbol", 0.72, false, false);
    }

    private static BoardPaletteHarmony ComputeContrastSafeHarmony(ImageData sample, bool darkSurface)
    {
        int plane = sample.Width * sample.Height;
        float[] px = sample.Pixels;

        double bestSatScore = -1;
        (double R, double G, double B) vibrant = (0.23, 0.51, 0.96);

        for (int i = 0; i < plane; i++)
        {
            float r = px[i];
            float g = sample.Channels >= 3 ? px[plane + i] : r;
            float b = sample.Channels >= 3 ? px[2 * plane + i] : r;

            float max = MathF.Max(r, MathF.Max(g, b));
            float min = MathF.Min(r, MathF.Min(g, b));
            float sat = max - min;
            float luma = 0.2126f * r + 0.7152f * g + 0.0722f * b;

            // Favor saturated mid-tones (neither blown white nor crushed black).
            double score = sat * (1.0 - Math.Abs(luma - 0.5) * 1.3);
            if (score > bestSatScore && sat > 0.08f)
            {
                bestSatScore = score;
                vibrant = (r, g, b);
            }
        }

        // Per-channel mean/std through Idrak.Vision.ChannelStatistics: the mean tints the secondary swatch.
        ChannelStatistics stats = ChannelStatistics.Compute(new SingleImageSampleSource(sample));

        // Adjust accent luminance for contrast against Light or Dark/Dracula card surfaces.
        (double ar, double ag, double ab) = TuneColorForSurface(vibrant.R, vibrant.G, vibrant.B, darkSurface ? 0.62 : 0.42);
        (double br, double bg, double bb) = TuneColorForSurface(vibrant.R, vibrant.G, vibrant.B, darkSurface ? 0.48 : 0.52);
        (double bgr, double bgg, double bgb) = darkSurface
            ? (0.12 + vibrant.R * 0.08, 0.14 + vibrant.G * 0.08, 0.18 + vibrant.B * 0.10)
            : (0.94 + vibrant.R * 0.05, 0.94 + vibrant.G * 0.05, 0.94 + vibrant.B * 0.05);

        double surfaceLuma = 0.2126 * bgr + 0.7152 * bgg + 0.0722 * bgb;
        double accentLuma = 0.2126 * ar + 0.7152 * ag + 0.0722 * ab;
        double contrast = (Math.Max(surfaceLuma, accentLuma) + 0.05) / (Math.Min(surfaceLuma, accentLuma) + 0.05);

        return new BoardPaletteHarmony(
            ToHex(ar, ag, ab),
            ToHex(br, bg, bb),
            ToHex(bgr, bgg, bgb),
            ToHex(stats.Mean[0], stats.Mean.Count > 1 ? stats.Mean[1] : stats.Mean[0], stats.Mean.Count > 2 ? stats.Mean[2] : stats.Mean[0]),
            Math.Round(contrast, 2));
    }

    private static (double R, double G, double B) TuneColorForSurface(double r, double g, double b, double targetLuma)
    {
        double luma = Math.Max(0.05, 0.2126 * r + 0.7152 * g + 0.0722 * b);
        double scale = targetLuma / luma;
        return (Math.Clamp(r * scale, 0.06, 0.96), Math.Clamp(g * scale, 0.06, 0.96), Math.Clamp(b * scale, 0.06, 0.96));
    }

    private static string ToHex(double r, double g, double b)
    {
        byte rb = (byte)Math.Clamp((int)Math.Round(r * 255.0), 0, 255);
        byte gb = (byte)Math.Clamp((int)Math.Round(g * 255.0), 0, 255);
        byte bb = (byte)Math.Clamp((int)Math.Round(b * 255.0), 0, 255);
        return $"#{rb:X2}{gb:X2}{bb:X2}";
    }

    private static ImageData NormalizeUnevenIllumination(ImageData image)
    {
        // Estimate smooth local background illumination using a wide Gaussian blur and divide out desk shadows.
        double radius = Math.Clamp(Math.Min(image.Width, image.Height) * 0.045, 6.0, 32.0);
        ImageData blurred = PillowImageOps.GaussianBlur(image, radius);

        int plane = image.Width * image.Height;
        float[] src = image.Pixels;
        float[] bg = blurred.Pixels;
        float[] outPixels = new float[src.Length];

        for (int i = 0; i < src.Length; i++)
        {
            float illum = Math.Max(0.15f, bg[i]);
            outPixels[i] = Math.Clamp((src[i] / illum) * 0.92f, 0f, 1f);
        }

        return new ImageData(outPixels, image.Channels, image.Height, image.Width);
    }

    private static ImageData CropImage(ImageData source, PixelBox box)
    {
        int x0 = Math.Clamp(box.X, 0, Math.Max(0, source.Width - 1));
        int y0 = Math.Clamp(box.Y, 0, Math.Max(0, source.Height - 1));
        int w = Math.Clamp(box.Width, 1, source.Width - x0);
        int h = Math.Clamp(box.Height, 1, source.Height - y0);

        float[] src = source.Pixels;
        float[] dst = new float[source.Channels * w * h];
        int srcPlane = source.Width * source.Height;
        int dstPlane = w * h;

        for (int c = 0; c < source.Channels; c++)
        {
            for (int y = 0; y < h; y++)
            {
                Array.Copy(
                    src,
                    (c * srcPlane) + ((y0 + y) * source.Width) + x0,
                    dst,
                    (c * dstPlane) + (y * w),
                    w);
            }
        }

        return new ImageData(dst, source.Channels, h, w);
    }

    private static bool TryValidateImagePath(string? path, out string? error)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            error = $"Image file not found: '{path}'.";
            return false;
        }

        if (!ImageCodecs.CanDecode(path))
        {
            error = $"Unsupported image format '{Path.GetExtension(path)}'. Supported: {string.Join(", ", ImageCodecs.Extensions)}.";
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>One decoded image as an Idrak <see cref="ISampleSource"/> ([C, H, W] features), for <see cref="ChannelStatistics.Compute"/>.</summary>
    private sealed class SingleImageSampleSource(ImageData image) : ISampleSource
    {
        public int Count => 1;

        public IReadOnlyList<int> FeatureShape { get; } = [image.Channels, image.Height, image.Width];

        public IReadOnlyList<int> TargetShape { get; } = [1];

        public void Read(int index, Span<float> features, Span<float> targets)
        {
            ArgumentOutOfRangeException.ThrowIfNotEqual(index, 0);
            image.Pixels.AsSpan(0, features.Length).CopyTo(features);
            targets.Clear();
        }
    }
}
