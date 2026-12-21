using System.Text;
using System.Text.RegularExpressions;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak implementation of <see cref="IAiTextAssistant"/>, <see cref="IFillInTheMiddlePort"/>,
/// and <see cref="IBulletSuggestionPort"/> using <c>Idrak.Text</c>, <c>Idrak.Text.Plugins</c>,
/// and <see cref="FillInMiddleFormats"/>.
/// </summary>
public sealed partial class IdrakTextAssistant :
    IAiTextAssistant,
    IFillInTheMiddlePort,
    IBulletSuggestionPort
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _modelHost;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakTextAssistant> _logger;

    public IdrakTextAssistant(
        ISettingsService settingsService,
        IdrakModelLocator modelLocator,
        IdrakModelHost modelHost,
        IOperationTracker operations,
        ILogger<IdrakTextAssistant> logger)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _modelHost = modelHost ?? throw new ArgumentNullException(nameof(modelHost));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        if (texts is null || texts.Count == 0)
        {
            return AiResult<string>.Fail("No text items were provided to summarize.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableSmartSummariesAndRewrite)
        {
            return AiResult<string>.NotConfigured("Idrak");
        }

        DiscoveredIdrakModel? modelInfo = _modelLocator.FindChatModel();
        if (modelInfo is null)
        {
            return AiResult<string>.NotConfigured("Idrak (no local chat/text model found)");
        }

        using IOperationHandle op = _operations.Begin("Idrak Summarize", $"Using {modelInfo.Name}", 10);
        try
        {
            string combined = string.Join(Environment.NewLine + Environment.NewLine, texts.Where(t => !string.IsNullOrWhiteSpace(t)));
            if (string.IsNullOrWhiteSpace(combined))
            {
                op.Complete("Empty text");
                return AiResult<string>.Fail("Provided texts contain no readable content.");
            }

            op.Report(30, $"Loading {modelInfo.Name}");
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(modelInfo.Path, ct).ConfigureAwait(false);

            op.Report(60, "Generating summary");
            string systemPrompt = "You are a concise, accurate assistant. Preserve the original language (Arabic or English) and produce a clear bulleted summary.";
            string userPrompt = $"Summarize the following notes clearly as concise bullet points:\n\n{TrimForPrompt(combined, 12000)}";

            string reply = await GenerateChatTextAsync(model, systemPrompt, userPrompt, maxTokens: 512, temperature: 0.25f, ct).ConfigureAwait(false);
            op.Complete("Summary complete");
            return string.IsNullOrWhiteSpace(reply)
                ? AiResult<string>.Fail("Model returned an empty summary.")
                : AiResult<string>.Ok(reply.Trim());
        }
        catch (OperationCanceledException)
        {
            op.Fail("Summary cancelled");
            return AiResult<string>.Fail("Summarization was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak SummarizeAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Summarization failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return AiResult<string>.Fail("Text to rewrite cannot be empty.");
        }

        if (string.IsNullOrWhiteSpace(instruction))
        {
            return AiResult<string>.Fail("Rewrite instruction cannot be empty.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableSmartSummariesAndRewrite)
        {
            return AiResult<string>.NotConfigured("Idrak");
        }

        DiscoveredIdrakModel? modelInfo = _modelLocator.FindChatModel();
        if (modelInfo is null)
        {
            return AiResult<string>.NotConfigured("Idrak (no local chat/text model found)");
        }

        using IOperationHandle op = _operations.Begin("Idrak Rewrite", $"Using {modelInfo.Name}", 10);
        try
        {
            op.Report(30, $"Loading {modelInfo.Name}");
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(modelInfo.Path, ct).ConfigureAwait(false);

            op.Report(60, "Rewriting text");
            string systemPrompt = "You rewrite user notes strictly following the given instruction. Return only the rewritten text without extra commentary.";
            string userPrompt = $"Instruction: {instruction.Trim()}\n\nText:\n{TrimForPrompt(text, 12000)}";

            string reply = await GenerateChatTextAsync(model, systemPrompt, userPrompt, maxTokens: 768, temperature: 0.3f, ct).ConfigureAwait(false);
            op.Complete("Rewrite complete");
            return string.IsNullOrWhiteSpace(reply)
                ? AiResult<string>.Fail("Model returned an empty rewrite.")
                : AiResult<string>.Ok(reply.Trim());
        }
        catch (OperationCanceledException)
        {
            op.Fail("Rewrite cancelled");
            return AiResult<string>.Fail("Rewrite was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak RewriteAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Rewrite failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> CompleteMiddleAsync(
        string prefix,
        string suffix,
        string? languageHint = null,
        CancellationToken ct = default)
    {
        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures)
        {
            return AiResult<string>.NotConfigured("Idrak");
        }

        DiscoveredIdrakModel? modelInfo = _modelLocator.FindFimModel();
        if (modelInfo is null)
        {
            return AiResult<string>.NotConfigured("Idrak (no local FIM/coding model found)");
        }

        using IOperationHandle op = _operations.Begin("Idrak FIM", $"Using {modelInfo.Name}", 10);
        try
        {
            op.Report(30, $"Loading {modelInfo.Name}");
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(modelInfo.Path, ct).ConfigureAwait(false);
            int ctxLength = Math.Min(4096, model.MaxPositions);

            op.Report(60, "Generating middle completion");
            if (model.Tokenizer is IPretrainedTokenizer pretrainedTokenizer
                && FillInMiddleFormats.Detect(pretrainedTokenizer) is { } formatName)
            {
                var fimContext = new FillInMiddleContext(pretrainedTokenizer, prefix ?? string.Empty, suffix ?? string.Empty)
                {
                    Path = BuildHintPath(languageHint)
                };
                IFillInMiddlePrompt fimPrompt = FillInMiddleFormats.Create(formatName, fimContext);
                GenerationOptions options = FillInMiddleFormats.Options(
                    fimPrompt,
                    new GenerationOptions
                    {
                        Temperature = 0.2f,
                        TopK = 20,
                        TopP = 0.95f,
                        RepeatPenalty = 1.05f,
                        NumPredict = 256,
                        NumCtx = ctxLength
                    });

                TextGenerator generator = model.CreateGenerator(contextLength: ctxLength);
                generator.KeepCache = false;
                try
                {
                    var (generated, _, _) = await generator.GenerateAsync(fimPrompt.Text, options, ct).ConfigureAwait(false);
                    op.Complete($"FIM ({formatName}) complete");
                    return AiResult<string>.Ok(generated);
                }
                finally
                {
                    generator.ReleaseCache();
                }
            }

            // Fallback when the loaded model's tokenizer lacks FIM special tokens.
            string fallbackPrompt = string.IsNullOrWhiteSpace(suffix)
                ? $"Complete the following {languageHint ?? "code"} continuation only (return only the completion):\n{prefix}"
                : $"Fill in the missing middle code between PREFIX and SUFFIX for {languageHint ?? "code"}. Return only the inserted code.\n\nPREFIX:\n{prefix}\n\nSUFFIX:\n{suffix}";

            string chatReply = await GenerateChatTextAsync(
                model,
                "You are a code completion engine. Output only the missing code with no markdown fences or explanation.",
                fallbackPrompt,
                maxTokens: 256,
                temperature: 0.2f,
                ct).ConfigureAwait(false);

            op.Complete("Completion complete");
            return AiResult<string>.Ok(StripMarkdownFences(chatReply));
        }
        catch (OperationCanceledException)
        {
            op.Fail("FIM cancelled");
            return AiResult<string>.Fail("Fill-in-the-middle completion was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak CompleteMiddleAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"FIM completion failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<IReadOnlyList<string>>> SuggestBulletsAsync(
        string title,
        int maxItems = 6,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return AiResult<IReadOnlyList<string>>.Fail("Title cannot be empty.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableSmartSummariesAndRewrite)
        {
            return AiResult<IReadOnlyList<string>>.NotConfigured("Idrak");
        }

        DiscoveredIdrakModel? modelInfo = _modelLocator.FindChatModel();
        if (modelInfo is null)
        {
            return AiResult<IReadOnlyList<string>>.NotConfigured("Idrak (no local chat/text model found)");
        }

        int capped = Math.Clamp(maxItems, 1, 15);
        using IOperationHandle op = _operations.Begin("Idrak Bullet Suggestions", title.Trim(), 10);
        try
        {
            op.Report(30, $"Loading {modelInfo.Name}");
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(modelInfo.Path, ct).ConfigureAwait(false);

            op.Report(60, "Generating bullet points");
            string systemPrompt = "You generate concise, actionable bullet points in the same language as the topic (Arabic or English). Output one bullet per line starting with '- '. No intro or outro.";
            string userPrompt = $"Suggest up to {capped} concise bullet points for the topic:\n{title.Trim()}";

            string reply = await GenerateChatTextAsync(model, systemPrompt, userPrompt, maxTokens: 320, temperature: 0.4f, ct).ConfigureAwait(false);
            IReadOnlyList<string> bullets = ParseBullets(reply, capped);

            op.Complete($"{bullets.Count} bullet(s)");
            return bullets.Count == 0
                ? AiResult<IReadOnlyList<string>>.Fail("Model did not return any bullet items.")
                : AiResult<IReadOnlyList<string>>.Ok(bullets);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Bullet suggestion cancelled");
            return AiResult<IReadOnlyList<string>>.Fail("Bullet suggestion was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak SuggestBulletsAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<IReadOnlyList<string>>.Fail($"Bullet suggestion failed: {ex.Message}");
        }
    }

    internal static async Task<string> GenerateChatTextAsync(
        PretrainedModel model,
        string systemPrompt,
        string userPrompt,
        int maxTokens,
        float temperature,
        CancellationToken ct)
    {
        int ctxLength = Math.Min(4096, model.MaxPositions);
        TextGenerator generator = model.CreateGenerator(contextLength: ctxLength);
        generator.KeepCache = false;

        var options = new GenerationOptions
        {
            Temperature = temperature,
            TopK = temperature <= 0f ? 1 : 20,
            TopP = temperature <= 0f ? 1f : 0.95f,
            RepeatPenalty = 1.05f,
            NumPredict = maxTokens,
            NumCtx = ctxLength
        };

        try
        {
            if (model.ChatTemplate is not null)
            {
                var chat = new ChatGenerator(generator, model.ChatTemplate);
                var request = new ChatRequest(
                    [
                        new ChatMessage("system", systemPrompt),
                        new ChatMessage("user", userPrompt)
                    ],
                    Think: false,
                    Options: options);
                ChatChunk response = await chat.ChatAsync(request, ct).ConfigureAwait(false);
                return response.Message?.Content ?? string.Empty;
            }

            string rawPrompt = $"{systemPrompt}\n\n{userPrompt}\n\nResponse:\n";
            var (text, _, _) = await generator.GenerateAsync(rawPrompt, options, ct).ConfigureAwait(false);
            return text;
        }
        finally
        {
            generator.ReleaseCache();
        }
    }

    internal static IReadOnlyList<string> ParseBullets(string raw, int maxItems)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var items = new List<string>();
        foreach (string line in raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            string cleaned = BulletPrefixRegex().Replace(line.Trim(), string.Empty).Trim();
            if (!string.IsNullOrWhiteSpace(cleaned))
            {
                items.Add(cleaned);
                if (items.Count >= maxItems)
                {
                    break;
                }
            }
        }

        return items;
    }

    private static string? BuildHintPath(string? languageHint)
    {
        if (string.IsNullOrWhiteSpace(languageHint))
        {
            return null;
        }

        string normalized = languageHint.Trim().ToLowerInvariant();
        return normalized switch
        {
            "c#" or "csharp" or "cs" => "scratch/snippet.cs",
            "python" or "py" => "scratch/snippet.py",
            "typescript" or "ts" => "scratch/snippet.ts",
            "javascript" or "js" => "scratch/snippet.js",
            "sql" => "scratch/query.sql",
            "xaml" or "xml" => "scratch/view.xaml",
            _ => $"scratch/snippet.{normalized.TrimStart('.')}"
        };
    }

    private static string StripMarkdownFences(string text)
    {
        string trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        int firstNewLine = trimmed.IndexOf('\n');
        if (firstNewLine < 0)
        {
            return trimmed;
        }

        string inner = trimmed[(firstNewLine + 1)..];
        int lastFence = inner.LastIndexOf("```", StringComparison.Ordinal);
        return lastFence >= 0 ? inner[..lastFence].Trim() : inner.Trim();
    }

    private static string TrimForPrompt(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[..maxChars] + "\n...[truncated]";

    [GeneratedRegex(@"^(?:[-*•]+|\d+[.)])\s+")]
    private static partial Regex BulletPrefixRegex();
}
