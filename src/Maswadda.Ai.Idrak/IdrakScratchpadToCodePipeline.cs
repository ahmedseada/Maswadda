using System.Text;
using Idrak.Models;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// 4-step Scratchpad-to-Code pipeline powered by Idrak:
/// 1) OCR selected images/PDFs (<see cref="IVisionOcrPort"/>)
/// 2) Transcribe selected audio notes (<see cref="IAudioTranscriptionPort"/>)
/// 3) Summarize all text into bullets (<see cref="IAiTextAssistant"/>)
/// 4) Generate copyable code or a structured coding-agent prompt using a local coding LLM (e.g., Qwen Coder).
/// </summary>
public sealed class IdrakScratchpadToCodePipeline : IScratchpadToCodePipeline
{
    private readonly ISettingsService _settingsService;
    private readonly ICanvasItemRepository _itemRepository;
    private readonly IVaultStorageService _vaultStorage;
    private readonly IVisionOcrPort _visionOcr;
    private readonly IAudioTranscriptionPort _audioTranscription;
    private readonly IAiTextAssistant _textAssistant;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _modelHost;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakScratchpadToCodePipeline> _logger;
    private readonly IAiPromptComposer _prompts;

    public IdrakScratchpadToCodePipeline(
        ISettingsService settingsService,
        ICanvasItemRepository itemRepository,
        IVaultStorageService vaultStorage,
        IVisionOcrPort visionOcr,
        IAudioTranscriptionPort audioTranscription,
        IAiTextAssistant textAssistant,
        IdrakModelLocator modelLocator,
        IdrakModelHost modelHost,
        IOperationTracker operations,
        ILogger<IdrakScratchpadToCodePipeline> logger,
        IAiPromptComposer? prompts = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _itemRepository = itemRepository ?? throw new ArgumentNullException(nameof(itemRepository));
        _vaultStorage = vaultStorage ?? throw new ArgumentNullException(nameof(vaultStorage));
        _visionOcr = visionOcr ?? throw new ArgumentNullException(nameof(visionOcr));
        _audioTranscription = audioTranscription ?? throw new ArgumentNullException(nameof(audioTranscription));
        _textAssistant = textAssistant ?? throw new ArgumentNullException(nameof(textAssistant));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _modelHost = modelHost ?? throw new ArgumentNullException(nameof(modelHost));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _prompts = prompts ?? AiPromptComposer.WithoutPersona;
    }

    /// <inheritdoc />
    public async Task<AiResult<CodingIdeaPipelineResult>> ConvertBoardSelectionAsync(
        Guid boardId,
        IReadOnlyList<Guid> selectedItemIds,
        CodingIdeaOutputKind outputKind,
        string? targetStackOrLanguage = null,
        CancellationToken ct = default)
    {
        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures)
        {
            return AiResult<CodingIdeaPipelineResult>.NotConfigured("Idrak");
        }

        DiscoveredIdrakModel? codingModel = _modelLocator.FindCodingModel();
        if (codingModel is null)
        {
            return AiResult<CodingIdeaPipelineResult>.NotConfigured("Idrak (no local coding or chat model found)");
        }

        using IOperationHandle op = _operations.Begin("Idrak Scratchpad → Code Pipeline", "Preparing selection", 0);
        try
        {
            IReadOnlyList<CanvasItem> boardItems = await _itemRepository.GetByBoardIdAsync(boardId, ct).ConfigureAwait(false);
            HashSet<Guid> filter = selectedItemIds is { Count: > 0 } ? [.. selectedItemIds] : [];
            List<CanvasItem> selected = filter.Count == 0
                ? [.. boardItems]
                : [.. boardItems.Where(i => filter.Contains(i.Id))];

            if (selected.Count == 0)
            {
                op.Fail("No items selected");
                return AiResult<CodingIdeaPipelineResult>.Fail("No board items were found for the pipeline.");
            }

            var extractedImageTexts = new List<string>();
            var transcribedAudioTexts = new List<string>();
            var allTexts = new List<string>();

            // Step 1 (0 -> 25%): OCR selected images & PDFs
            List<CanvasItem> visualItems = [.. selected.Where(i => i.ItemType is CanvasItemType.Image or CanvasItemType.Pdf)];
            op.Report(5, $"Step 1/4: Scanning {visualItems.Count} image/PDF card(s)");
            for (int i = 0; i < visualItems.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                CanvasItem item = visualItems[i];
                if (!string.IsNullOrWhiteSpace(item.FilePath))
                {
                    string resolved = _vaultStorage.ResolveAbsolutePath(item.FilePath);
                    AiResult<string> ocr = await _visionOcr.ExtractTextOrDescribeAsync(resolved, ct).ConfigureAwait(false);
                    if (ocr.IsSuccess && !string.IsNullOrWhiteSpace(ocr.Value))
                    {
                        extractedImageTexts.Add(ocr.Value!);
                        allTexts.Add($"[Image/PDF: {item.Title}]\n{ocr.Value}");
                    }
                    else
                    {
                        _logger.LogInformation("OCR skipped for '{Title}': {Reason}", item.Title, ocr.Message);
                    }
                }

                if (!string.IsNullOrWhiteSpace(item.TextContent))
                {
                    allTexts.Add($"[Note on {item.Title}]\n{item.TextContent}");
                }

                op.Report(5.0 + 20.0 * (i + 1) / Math.Max(1, visualItems.Count), $"Step 1/4: OCR {i + 1}/{visualItems.Count}");
            }

            // Step 2 (25 -> 50%): Transcribe selected audio items
            List<CanvasItem> audioItems = [.. selected.Where(i => i.ItemType == CanvasItemType.Audio)];
            op.Report(25, $"Step 2/4: Transcribing {audioItems.Count} voice note(s)");
            for (int i = 0; i < audioItems.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                CanvasItem item = audioItems[i];
                if (!string.IsNullOrWhiteSpace(item.FilePath))
                {
                    string resolved = _vaultStorage.ResolveAbsolutePath(item.FilePath);
                    AiResult<string> transcript = await _audioTranscription.TranscribeAsync(resolved, ct).ConfigureAwait(false);
                    if (transcript.IsSuccess && !string.IsNullOrWhiteSpace(transcript.Value))
                    {
                        transcribedAudioTexts.Add(transcript.Value!);
                        allTexts.Add($"[Voice Note: {item.Title}]\n{transcript.Value}");
                    }
                    else
                    {
                        _logger.LogInformation("Transcription skipped for '{Title}': {Reason}", item.Title, transcript.Message);
                    }
                }

                if (!string.IsNullOrWhiteSpace(item.TextContent))
                {
                    allTexts.Add($"[Transcript note on {item.Title}]\n{item.TextContent}");
                }

                op.Report(25.0 + 25.0 * (i + 1) / Math.Max(1, audioItems.Count), $"Step 2/4: Audio {i + 1}/{audioItems.Count}");
            }

            // Gather plain text, link, and file notes
            foreach (CanvasItem item in selected.Where(i => i.ItemType is not CanvasItemType.Image and not CanvasItemType.Pdf and not CanvasItemType.Audio))
            {
                string block = FormatNonMediaItem(item);
                if (!string.IsNullOrWhiteSpace(block))
                {
                    allTexts.Add(block);
                }
            }

            if (allTexts.Count == 0)
            {
                op.Fail("No readable content");
                return AiResult<CodingIdeaPipelineResult>.Fail(
                    "No text, OCR output, or audio transcript could be gathered from the selected cards.");
            }

            // Step 3 (50 -> 75%): Summarize all gathered text into a bullet list
            op.Report(55, "Step 3/4: Summarizing scratchpad notes");
            IReadOnlyList<string> summaryBullets;
            AiResult<string> summaryResult = await _textAssistant.SummarizeAsync(allTexts, ct).ConfigureAwait(false);
            if (summaryResult.IsSuccess && !string.IsNullOrWhiteSpace(summaryResult.Value))
            {
                summaryBullets = IdrakTextAssistant.ParseBullets(summaryResult.Value!, maxItems: 12);
                if (summaryBullets.Count == 0)
                {
                    summaryBullets = [summaryResult.Value!.Trim()];
                }
            }
            else
            {
                summaryBullets = [.. allTexts.Take(8).Select(t => t.Length > 220 ? t[..220] + "..." : t)];
            }

            op.Report(75, $"Step 4/4: Generating {outputKind} via {codingModel.Name}");

            // Step 4 (75 -> 100%): Generate copyable code OR agent prompt via coding LLM
            PretrainedModel loadedCoding = await _modelHost.GetOrLoadPretrainedAsync(codingModel.Path, ct).ConfigureAwait(false);
            string stack = string.IsNullOrWhiteSpace(targetStackOrLanguage) ? "C# / .NET 10" : targetStackOrLanguage.Trim();
            string contextBlock = BuildCodingContext(allTexts, summaryBullets);

            (string systemPrompt, string userPrompt) = outputKind == CodingIdeaOutputKind.CopyableCode
                ? (
                    $"You are an expert {stack} software engineer. Turn the user's scratchpad ideas into clean, complete, copyable {stack} code. Output well-structured code and brief inline comments.",
                    $"Target stack: {stack}\n\nSynthesized requirements & notes:\n{contextBlock}\n\nGenerate clean, production-quality {stack} code implementing these ideas.")
                : (
                    "You are a principal software architect writing a crystal-clear, actionable prompt for an autonomous AI coding agent. Include Objective, Requirements, Technical Plan, Edge Cases, and Verification Criteria.",
                    $"Target stack: {stack}\n\nSynthesized requirements & notes:\n{contextBlock}\n\nWrite a complete coding-agent prompt ready to paste into an AI coding assistant.");

            string generated = await IdrakTextAssistant.GenerateChatTextAsync(
                loadedCoding,
                _prompts.ComposeSystem(systemPrompt).SystemPrompt,
                userPrompt,
                maxTokens: 1024,
                temperature: 0.25f,
                ct).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(generated))
            {
                op.Fail("Coding model returned empty output");
                return AiResult<CodingIdeaPipelineResult>.Fail("Coding model returned an empty response.");
            }

            op.Report(100, "Pipeline complete");
            op.Complete("Generated output");

            return AiResult<CodingIdeaPipelineResult>.Ok(new CodingIdeaPipelineResult(
                extractedImageTexts,
                transcribedAudioTexts,
                summaryBullets,
                generated.Trim(),
                outputKind));
        }
        catch (OperationCanceledException)
        {
            op.Fail("Pipeline cancelled");
            return AiResult<CodingIdeaPipelineResult>.Fail("Scratchpad-to-Code pipeline was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "IdrakScratchpadToCodePipeline failed on board {BoardId}.", boardId);
            op.Fail(ex.Message, ex);
            return AiResult<CodingIdeaPipelineResult>.Fail($"Pipeline failed: {ex.Message}");
        }
    }

    private static string FormatNonMediaItem(CanvasItem item)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(item.Title) && !item.Title.Equals("Untitled", StringComparison.OrdinalIgnoreCase))
        {
            sb.Append($"[{item.ItemType}: {item.Title}]");
        }

        if (!string.IsNullOrWhiteSpace(item.TextContent))
        {
            if (sb.Length > 0)
            {
                sb.AppendLine();
            }

            sb.Append(item.TextContent.Trim());
        }

        return sb.ToString();
    }

    private static string BuildCodingContext(IReadOnlyList<string> allTexts, IReadOnlyList<string> bullets)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Summary Bullets:");
        foreach (string bullet in bullets)
        {
            sb.Append("- ").AppendLine(bullet);
        }

        sb.AppendLine();
        sb.AppendLine("Detailed Notes:");
        string combined = string.Join("\n\n", allTexts);
        sb.Append(combined.Length <= 8000 ? combined : combined[..8000] + "\n...[truncated]");
        return sb.ToString();
    }
}
