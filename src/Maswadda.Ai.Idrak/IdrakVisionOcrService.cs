using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Idrak.Abstraction.Data;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Text.Generation;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak vision &amp; document OCR service: uses <c>Idrak.Imaging</c> + <c>Idrak.Vision.Plugins</c>
/// (Gemma 3 / Qwen2.5-VL via <see cref="ImageReader"/>) for images and native PDF text stream extraction for PDFs.
/// </summary>
public sealed partial class IdrakVisionOcrService : IVisionOcrPort
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _modelHost;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakVisionOcrService> _logger;

    public IdrakVisionOcrService(
        ISettingsService settingsService,
        IdrakModelLocator modelLocator,
        IdrakModelHost modelHost,
        IOperationTracker operations,
        ILogger<IdrakVisionOcrService> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _modelHost = modelHost ?? throw new ArgumentNullException(nameof(modelHost));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> ExtractTextOrDescribeAsync(string imageOrPdfPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(imageOrPdfPath) || !File.Exists(imageOrPdfPath))
        {
            return AiResult<string>.Fail($"File not found: '{imageOrPdfPath}'.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableImageAndPdfOcr)
        {
            return AiResult<string>.NotConfigured("Idrak");
        }

        string fileName = Path.GetFileName(imageOrPdfPath);
        if (Path.GetExtension(imageOrPdfPath).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            return await ExtractPdfTextAsync(imageOrPdfPath, fileName, ct).ConfigureAwait(false);
        }

        DiscoveredIdrakModel? vlmModel = _modelLocator.FindVisionModel();
        if (vlmModel is null)
        {
            return AiResult<string>.NotConfigured("Idrak (no local Gemma3 / Qwen2.5-VL vision model found)");
        }

        using IOperationHandle op = _operations.Begin("Idrak Vision OCR", fileName, 10);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(_logger);
            // Trigger LibraryDefaults registration for built-in image codecs (png, jpeg, bmp, netpbm).
            if (!ImageCodecs.CanDecode(imageOrPdfPath))
            {
                op.Fail("Unsupported image format");
                return AiResult<string>.Fail(
                    $"Unsupported image format for '{fileName}'. Supported: {string.Join(", ", ImageCodecs.Extensions)}.");
            }

            op.Report(30, $"Loading {vlmModel.Name}");
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(
                vlmModel.Path,
                IdrakWorkloadKind.Vision,
                isTinyOrFim: false,
                ct).ConfigureAwait(false);
            if (model.Vision is null)
            {
                op.Fail("Selected model has no vision encoder");
                return AiResult<string>.Fail($"Model '{vlmModel.Name}' does not have a vision encoder.");
            }

            op.Report(55, $"Reading {fileName}");
            ChatImage image = await Task.Run(() => ChatImage.FromFile(imageOrPdfPath), ct).ConfigureAwait(false);
            string prompt = settings.DefaultRtlText
                ? "Extract all visible text (Arabic or English) faithfully, preserving structure. If there is no text, briefly describe the diagram or image."
                : "Extract all visible text faithfully, preserving structure. If there is no text, briefly describe the image.";

            ImageReading reading = await Task.Run(() =>
            {
                using var reader = new ImageReader(model, new ImageReaderOptions
                {
                    ContextLength = Math.Min(4096, model.MaxPositions),
                    KeepCache = false
                });
                return reader.Read(
                    new ImageReadRequest(image, prompt) { MaxTokens = 1024 },
                    cancellationToken: ct);
            }, ct).ConfigureAwait(false);

            string text = reading.Text.Trim();
            op.Complete("OCR complete");
            return string.IsNullOrWhiteSpace(text)
                ? AiResult<string>.Fail("Vision OCR returned empty text.")
                : AiResult<string>.Ok(text);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Vision OCR cancelled");
            return AiResult<string>.Fail("Vision OCR was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak Vision OCR failed for {ImagePath}.", imageOrPdfPath);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Vision OCR failed: {ex.Message}");
        }
    }

    private async Task<AiResult<string>> ExtractPdfTextAsync(string pdfPath, string fileName, CancellationToken ct)
    {
        using IOperationHandle op = _operations.Begin("Idrak PDF Text Extraction", fileName, 15);
        try
        {
            byte[] pdfBytes = await File.ReadAllBytesAsync(pdfPath, ct).ConfigureAwait(false);
            op.Report(50, "Extracting native PDF text");
            string extracted = await Task.Run(() => ExtractNativePdfText(pdfBytes, ct), ct).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(extracted))
            {
                op.Complete($"Extracted {extracted.Length} chars");
                return AiResult<string>.Ok(extracted);
            }

            // Note: Idrak.Data on the maswadda-main worktree does not yet ship a PDF page rasterizer/reader.
            op.Fail("No native PDF text found");
            return AiResult<string>.Fail(
                $"No extractable native text was found in '{fileName}'. Scanned PDF rasterization is not available in Idrak.Data yet.");
        }
        catch (OperationCanceledException)
        {
            op.Fail("PDF extraction cancelled");
            return AiResult<string>.Fail("PDF extraction was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "PDF text extraction failed for {PdfPath}.", pdfPath);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"PDF extraction failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Lightweight native PDF content-stream text extractor supporting plain and FlateDecode streams.
    /// </summary>
    internal static string ExtractNativePdfText(byte[] pdfBytes, CancellationToken ct = default)
    {
        if (pdfBytes.Length < 8)
        {
            return string.Empty;
        }

        string latin1 = Encoding.Latin1.GetString(pdfBytes);
        var sb = new StringBuilder();

        foreach (Match streamMatch in PdfStreamRegex().Matches(latin1))
        {
            ct.ThrowIfCancellationRequested();
            string dict = streamMatch.Groups["dict"].Value;
            int start = streamMatch.Groups["body"].Index;
            int length = streamMatch.Groups["body"].Length;
            if (length <= 0)
            {
                continue;
            }

            string contentText;
            if (dict.Contains("/FlateDecode", StringComparison.OrdinalIgnoreCase))
            {
                contentText = TryDecompressFlate(pdfBytes, start, length);
            }
            else
            {
                contentText = Encoding.Latin1.GetString(pdfBytes, start, length);
            }

            if (contentText.Length > 0)
            {
                AppendTextOperators(contentText, sb);
            }
        }

        // Also scan top-level uncompressed BT...ET blocks if no stream blocks matched.
        if (sb.Length == 0)
        {
            AppendTextOperators(latin1, sb);
        }

        return sb.ToString().Trim();
    }

    private static string TryDecompressFlate(byte[] pdfBytes, int offset, int length)
    {
        try
        {
            using var ms = new MemoryStream(pdfBytes, offset, length, writable: false);
            using var zlib = new ZLibStream(ms, CompressionMode.Decompress);
            using var reader = new StreamReader(zlib, Encoding.Latin1);
            return reader.ReadToEnd();
        }
        catch
        {
            try
            {
                using var ms = new MemoryStream(pdfBytes, offset, length, writable: false);
                using var deflate = new DeflateStream(ms, CompressionMode.Decompress);
                using var reader = new StreamReader(deflate, Encoding.Latin1);
                return reader.ReadToEnd();
            }
            catch
            {
                return string.Empty;
            }
        }
    }

    private static void AppendTextOperators(string content, StringBuilder output)
    {
        foreach (Match bt in PdfTextBlockRegex().Matches(content))
        {
            string block = bt.Value;
            int before = output.Length;
            foreach (Match op in PdfLiteralTextRegex().Matches(block))
            {
                string raw = op.Groups["str"].Value;
                string unescaped = UnescapePdfLiteral(raw);
                if (unescaped.Length > 0)
                {
                    output.Append(unescaped);
                }
            }

            if (output.Length > before)
            {
                output.AppendLine();
            }
        }
    }

    private static string UnescapePdfLiteral(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '\\' && i + 1 < raw.Length)
            {
                char next = raw[++i];
                switch (next)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case '(' or ')' or '\\': sb.Append(next); break;
                    default:
                        if (next is >= '0' and <= '7')
                        {
                            int octal = next - '0';
                            for (int k = 0; k < 2 && i + 1 < raw.Length && raw[i + 1] is >= '0' and <= '7'; k++)
                            {
                                octal = (octal * 8) + (raw[++i] - '0');
                            }

                            sb.Append((char)octal);
                        }
                        else
                        {
                            sb.Append(next);
                        }

                        break;
                }
            }
            else if (!char.IsControl(c) || c is '\n' or '\r' or '\t')
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    [GeneratedRegex(@"<<(?<dict>.*?)>>\s*stream\r?\n(?<body>[\s\S]*?)\r?\nendstream", RegexOptions.Singleline)]
    private static partial Regex PdfStreamRegex();

    [GeneratedRegex(@"BT\b[\s\S]*?\bET\b", RegexOptions.Singleline)]
    private static partial Regex PdfTextBlockRegex();

    [GeneratedRegex(@"\((?<str>(?:\\.|[^\\)])*)\)")]
    private static partial Regex PdfLiteralTextRegex();
}
