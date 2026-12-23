using Idrak.Abstraction.Data;
using Idrak.Imaging;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Pure-.NET vault image compactor and non-destructive preview enhancement service powered by
/// <c>Idrak.Imaging</c> (<see cref="ImageCodecs"/>, <see cref="PillowImageOps"/>, <see cref="JpegEncoder"/>,
/// and <see cref="ImageEncoders"/>) with zero native dependencies (L1.08, L1.09).
/// </summary>
public sealed class IdrakImageService : IVaultImageCompactorPort, IImageEnhancementPort
{
    private readonly IVaultStorageService _vault;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakImageService> _logger;

    public IdrakImageService(
        IVaultStorageService vault,
        IOperationTracker operations,
        ILogger<IdrakImageService> logger)
    {
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AiResult<ImageCompactionResult>> CompactImageAsync(
        Guid boardId,
        string sourceFilePath,
        int maxDimension = 1920,
        int jpegQuality = 82,
        CancellationToken ct = default)
    {
        if (boardId == Guid.Empty)
        {
            return AiResult<ImageCompactionResult>.Fail("BoardId cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
        {
            return AiResult<ImageCompactionResult>.Fail($"Image file not found: '{sourceFilePath}'.");
        }

        string fileName = Path.GetFileName(sourceFilePath);
        using IOperationHandle op = _operations.Begin("Compact Image", fileName, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            byte[] originalBytes = await File.ReadAllBytesAsync(sourceFilePath, ct).ConfigureAwait(false);
            long originalSize = originalBytes.LongLength;

            op.Report(40, "Encoding JPEG");
            (byte[] compacted, int width, int height) = await Task.Run(
                () => CompactBytesCore(originalBytes, maxDimension, jpegQuality),
                ct).ConfigureAwait(false);

            op.Report(80, "Saving to vault");
            string relPath = await _vault.SaveBytesAsync(boardId, ".jpg", compacted, ct).ConfigureAwait(false);
            op.Complete($"{originalSize / 1024.0:F0} KB → {compacted.LongLength / 1024.0:F0} KB");

            return AiResult<ImageCompactionResult>.Ok(new ImageCompactionResult(
                relPath,
                originalSize,
                compacted.LongLength,
                width,
                height));
        }
        catch (OperationCanceledException)
        {
            op.Fail("Image compaction cancelled");
            return AiResult<ImageCompactionResult>.Fail("Image compaction was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CompactImageAsync failed for {ImagePath}.", sourceFilePath);
            op.Fail(ex.Message, ex);
            return AiResult<ImageCompactionResult>.Fail($"Image compaction failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<byte[]>> CompactImageBytesAsync(
        byte[] imageBytes,
        int maxDimension = 1920,
        int jpegQuality = 82,
        CancellationToken ct = default)
    {
        if (imageBytes is null || imageBytes.Length == 0)
        {
            return AiResult<byte[]>.Fail("Image buffer is empty.");
        }

        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            (byte[] compacted, _, _) = await Task.Run(
                () => CompactBytesCore(imageBytes, maxDimension, jpegQuality),
                ct).ConfigureAwait(false);
            return AiResult<byte[]>.Ok(compacted);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "CompactImageBytesAsync failed.");
            return AiResult<byte[]>.Fail($"Image compaction failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<byte[]>> ApplyEnhancementAsync(
        string imageFilePath,
        ImageEnhancementPreset preset,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imageFilePath) || !File.Exists(imageFilePath))
        {
            return AiResult<byte[]>.Fail($"Image file not found: '{imageFilePath}'.");
        }

        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            byte[] rawBytes = await File.ReadAllBytesAsync(imageFilePath, ct).ConfigureAwait(false);
            if (preset == ImageEnhancementPreset.Reset)
            {
                return AiResult<byte[]>.Ok(rawBytes);
            }

            byte[] enhancedPng = await Task.Run(() => ApplyPresetCore(rawBytes, preset), ct).ConfigureAwait(false);
            return AiResult<byte[]>.Ok(enhancedPng);
        }
        catch (OperationCanceledException)
        {
            return AiResult<byte[]>.Fail("Image enhancement was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "ApplyEnhancementAsync ({Preset}) failed for {Path}.", preset, imageFilePath);
            return AiResult<byte[]>.Fail($"Image enhancement failed: {ex.Message}");
        }
    }

    private static (byte[] Bytes, int Width, int Height) CompactBytesCore(byte[] rawBytes, int maxDimension, int jpegQuality)
    {
        ImageData decoded = ImageCodecs.Decode(rawBytes);
        int cappedDim = Math.Clamp(maxDimension, 256, 8192);
        int quality = Math.Clamp(jpegQuality, 20, 98);

        ImageData resized = (decoded.Width > cappedDim || decoded.Height > cappedDim)
            ? PillowImageOps.ScaleDown(decoded, cappedDim, cappedDim)
            : decoded;

        byte[] jpeg = JpegEncoder.Encode(resized, quality: quality, optimize: true);
        return (jpeg, resized.Width, resized.Height);
    }

    private static byte[] ApplyPresetCore(byte[] rawBytes, ImageEnhancementPreset preset)
    {
        ImageData image = ImageCodecs.Decode(rawBytes);
        ImageData processed = preset switch
        {
            ImageEnhancementPreset.AutoContrast =>
                PillowImageOps.Autocontrast(image, cutoffLow: 1.0, cutoffHigh: 1.0, preserveTone: true),

            ImageEnhancementPreset.Sharpen =>
                PillowImageOps.UnsharpMask(image, radius: 1.6, percent: 150, threshold: 3),

            ImageEnhancementPreset.Grayscale =>
                ToGrayscaleImage(image),

            ImageEnhancementPreset.BoostWhiteboardInk =>
                PillowImageOps.Gamma(
                    PillowImageOps.Sharpness(
                        PillowImageOps.Contrast(
                            PillowImageOps.Autocontrast(image, cutoffLow: 1.5, cutoffHigh: 1.5, preserveTone: true),
                            1.35),
                        1.5),
                    0.85),

            _ => image
        };

        return ImageEncoders.Get("png").Encode(processed);
    }

    private static ImageData ToGrayscaleImage(ImageData image)
    {
        if (image.Channels == 1)
        {
            return image;
        }

        float[] grey = image.Resize(1, image.Height, image.Width);
        return new ImageData(grey, 1, image.Height, image.Width);
    }
}
