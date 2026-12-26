using System.Text;
using Maswadda.Application.Ai;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Scratchpad-to-code pipeline: OCR of selected images, transcription of voice notes, a bullet summary, then copyable
/// code or a coding-agent prompt from the user's chat model.
/// </summary>
public sealed class IdrakScratchpadToCodePipeline : IdrakAiServiceBase, IScratchpadToCodePipeline
{
    private readonly ICanvasItemRepository _itemRepository;
    private readonly IVaultStorageService _vaultStorage;
    private readonly IVisionOcrPort _visionOcr;
    private readonly IAudioTranscriptionPort _audioTranscription;
    private readonly IAiTextAssistant _textAssistant;

    public IdrakScratchpadToCodePipeline(
        IdrakAiContext ai,
        ICanvasItemRepository itemRepository,
        IVaultStorageService vaultStorage,
        IVisionOcrPort visionOcr,
        IAudioTranscriptionPort audioTranscription,
        IAiTextAssistant textAssistant)
        : base(ai)
    {
        _itemRepository = itemRepository ?? throw new ArgumentNullException(nameof(itemRepository));
        _vaultStorage = vaultStorage ?? throw new ArgumentNullException(nameof(vaultStorage));
        _visionOcr = visionOcr ?? throw new ArgumentNullException(nameof(visionOcr));
        _audioTranscription = audioTranscription ?? throw new ArgumentNullException(nameof(audioTranscription));
        _textAssistant = textAssistant ?? throw new ArgumentNullException(nameof(textAssistant));
    }

    /// <inheritdoc />
    public Task<AiResult<CodingIdeaPipelineResult>> ConvertBoardSelectionAsync(
        Guid boardId,
        IReadOnlyList<Guid> selectedItemIds,
        CodingIdeaOutputKind outputKind,
        string? targetStackOrLanguage = null,
        CancellationToken ct = default) =>
        ConvertBoardSelectionAsync(boardId, selectedItemIds, outputKind, targetStackOrLanguage, preview: null, ct);

    /// <inheritdoc />
    public Task<AiResult<CodingIdeaPipelineResult>> ConvertBoardSelectionAsync(
        Guid boardId,
        IReadOnlyList<Guid> selectedItemIds,
        CodingIdeaOutputKind outputKind,
        string? targetStackOrLanguage,
        IProgress<string>? preview,
        CancellationToken ct = default) =>
        RunAsync(AiFeatureId.ScratchpadToCode, "Preparing the selection", async run =>
        {
            IReadOnlyList<CanvasItem> boardItems = await _itemRepository.GetByBoardIdAsync(boardId, run.Token).ConfigureAwait(false);
            HashSet<Guid> filter = selectedItemIds is { Count: > 0 } ? [.. selectedItemIds] : [];
            List<CanvasItem> selected = filter.Count == 0 ? [.. boardItems] : [.. boardItems.Where(i => filter.Contains(i.Id))];
            if (selected.Count == 0)
            {
                return AiResult<CodingIdeaPipelineResult>.Fail("No cards were found for the pipeline.");
            }

            var imageTexts = new List<string>();
            var audioTexts = new List<string>();
            var allTexts = new List<string>();

            List<CanvasItem> visual = [.. selected.Where(i => i.ItemType == CanvasItemType.Image)];
            for (int i = 0; i < visual.Count; i++)
            {
                run.Token.ThrowIfCancellationRequested();
                CanvasItem item = visual[i];
                run.Report(5 + (20.0 * i / Math.Max(1, visual.Count)), $"Step 1/4: reading {item.Title}");
                if (!string.IsNullOrWhiteSpace(item.FilePath))
                {
                    AiResult<string> ocr = await _visionOcr.ExtractTextOrDescribeAsync(_vaultStorage.ResolveAbsolutePath(item.FilePath), run.Token).ConfigureAwait(false);
                    if (ocr.IsSuccess)
                    {
                        imageTexts.Add(ocr.Value!);
                        allTexts.Add($"[Image: {item.Title}]\n{ocr.Value}");
                    }
                    else
                    {
                        Logger.LogInformation("OCR skipped for '{Title}': {Reason}", item.Title, ocr.Message);
                    }
                }

                if (!string.IsNullOrWhiteSpace(item.TextContent))
                {
                    allTexts.Add($"[Note on {item.Title}]\n{item.TextContent}");
                }
            }

            List<CanvasItem> audio = [.. selected.Where(i => i.ItemType == CanvasItemType.Audio)];
            for (int i = 0; i < audio.Count; i++)
            {
                run.Token.ThrowIfCancellationRequested();
                CanvasItem item = audio[i];
                run.Report(25 + (25.0 * i / Math.Max(1, audio.Count)), $"Step 2/4: transcribing {item.Title}");
                if (!string.IsNullOrWhiteSpace(item.FilePath))
                {
                    AiResult<string> transcript = await _audioTranscription.TranscribeAsync(_vaultStorage.ResolveAbsolutePath(item.FilePath), run.Token).ConfigureAwait(false);
                    if (transcript.IsSuccess)
                    {
                        audioTexts.Add(transcript.Value!);
                        allTexts.Add($"[Voice note: {item.Title}]\n{transcript.Value}");
                    }
                    else
                    {
                        Logger.LogInformation("Transcription skipped for '{Title}': {Reason}", item.Title, transcript.Message);
                    }
                }

                if (!string.IsNullOrWhiteSpace(item.TextContent))
                {
                    allTexts.Add($"[Transcript note on {item.Title}]\n{item.TextContent}");
                }
            }

            foreach (CanvasItem item in selected.Where(i => i.ItemType is not (CanvasItemType.Image or CanvasItemType.Audio) && !PrivateCards.Has(i.ItemType)))
            {
                string block = FormatNonMediaItem(item);
                if (!string.IsNullOrWhiteSpace(block))
                {
                    allTexts.Add(block);
                }
            }

            if (allTexts.Count == 0)
            {
                return AiResult<CodingIdeaPipelineResult>.Fail("No text, OCR output or transcript could be gathered from the selected cards.");
            }

            run.Report(55, "Step 3/4: summarizing the notes");
            AiResult<string> summary = await _textAssistant.SummarizeAsync(allTexts, preview, run.Token).ConfigureAwait(false);
            IReadOnlyList<string> bullets = summary.IsSuccess ? IdrakTextAssistant.ParseBullets(summary.Value!, 12) : [];
            if (bullets.Count == 0)
            {
                bullets = summary.IsSuccess ? [summary.Value!.Trim()] : [.. allTexts.Take(8).Select(t => t.Length > 220 ? t[..220] + "..." : t)];
            }

            run.Report(75, $"Step 4/4: writing the {(outputKind == CodingIdeaOutputKind.CopyableCode ? "code" : "agent prompt")}");
            string stack = string.IsNullOrWhiteSpace(targetStackOrLanguage) ? "C# / .NET 10" : targetStackOrLanguage.Trim();
            string context = BuildCodingContext(allTexts, bullets);
            (string system, string user) = outputKind == CodingIdeaOutputKind.CopyableCode
                ? ($"You are an expert {stack} software engineer. Turn the user's scratchpad ideas into clean, complete, copyable {stack} code with brief comments.",
                    $"Target stack: {stack}\n\nRequirements and notes:\n{context}\n\nWrite the {stack} code.")
                : ("You are a software architect writing a clear, actionable prompt for an AI coding agent. Include Objective, Requirements, Technical Plan, Edge Cases and Verification Criteria.",
                    $"Target stack: {stack}\n\nRequirements and notes:\n{context}\n\nWrite the coding-agent prompt.");
            preview?.Report(string.Empty);
            string generated = await run.ChatAsync(system, user, maxTokens: 512, temperature: 0.25f, preview: preview).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(generated)
                ? AiResult<CodingIdeaPipelineResult>.Fail("The model returned an empty response.")
                : AiResult<CodingIdeaPipelineResult>.Ok(new CodingIdeaPipelineResult(imageTexts, audioTexts, bullets, generated.Trim(), outputKind));
        }, ct);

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
        sb.Append(combined.Length <= 6000 ? combined : combined[..6000] + "\n...[truncated]");
        return sb.ToString();
    }
}
