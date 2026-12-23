using System.Text.RegularExpressions;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Abstractions;
using Idrak.Text.Generation;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Real Idrak implementation of <see cref="IAiTextAssistant"/>, <see cref="IFillInTheMiddlePort"/> (L1.01),
/// <see cref="IBulletSuggestionPort"/>, and <see cref="ICardLanguagePort"/> (L1.03, L1.05) with speculative
/// decoding support (L1.02), <see cref="ScriptDriftGuard"/> validation (L1.04), and live telemetry reporting (L1.14).
/// </summary>
public sealed partial class IdrakTextAssistant :
    IAiTextAssistant,
    IFillInTheMiddlePort,
    IBulletSuggestionPort,
    ICardLanguagePort
{
    private readonly ISettingsService _settingsService;
    private readonly IdrakModelLocator _modelLocator;
    private readonly IdrakModelHost _modelHost;
    private readonly IOperationTracker _operations;
    private readonly ILogger<IdrakTextAssistant> _logger;
    private readonly IHardwareTelemetryPort? _telemetry;
    private readonly IAiPromptComposer _prompts;
    private readonly SemaphoreSlim _fimCacheGate = new(1, 1);

    private string? _cachedFimModelKey;
    private TextGenerator? _cachedFimGenerator;

    public IdrakTextAssistant(
        ISettingsService settingsService,
        IdrakModelLocator modelLocator,
        IdrakModelHost modelHost,
        IOperationTracker operations,
        ILogger<IdrakTextAssistant> logger,
        IHardwareTelemetryPort? telemetry = null,
        IAiPromptComposer? prompts = null)
    {
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _modelLocator = modelLocator ?? throw new ArgumentNullException(nameof(modelLocator));
        _modelHost = modelHost ?? throw new ArgumentNullException(nameof(modelHost));
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _telemetry = telemetry;
        _prompts = prompts ?? AiPromptComposer.WithoutPersona;
    }

    /// <inheritdoc />
    public AiTextModelStatus GetTextModelStatus()
    {
        if (!_settingsService.Current.EnableAiFeatures)
        {
            return AiTextModelStatus.Unavailable("AI features are turned off. Fix: Settings → AI → Enable AI features.");
        }

        DiscoveredIdrakModel? model = _modelLocator.FindTinyChatModel();
        return model is null
            ? AiTextModelStatus.Unavailable(
                $"No tiny chat model (about 1B parameters or less) was found in {_modelLocator.GetModelsRootDirectory()}. "
                + "Fix: download Qwen3-0.6B (about 1.5 GB, runs on CPU) into the models folder, or point Settings → AI → models folder at one.")
            : new AiTextModelStatus(true, model.Name, $"{model.Name} (tiny tier, CPU-capable) is ready.");
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> GenerateAsync(AiTextRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            return AiResult<string>.Fail("The request is empty.");
        }

        if (!_settingsService.Current.EnableAiFeatures)
        {
            return AiResult<string>.NotConfigured("Idrak (AI features are turned off)");
        }

        // Tiny tier by default: every caller of GenerateAsync must work on a CPU-only machine.
        DiscoveredIdrakModel? modelInfo = _modelLocator.FindTinyChatModel();
        if (modelInfo is null)
        {
            return AiResult<string>.NotConfigured("Idrak (no tiny local chat model, about 1B parameters or less, found)");
        }

        AiComposedPrompt prompt = _prompts.Compose(request);
        using IOperationHandle op = _operations.Begin(request.OperationName, $"Using {modelInfo.Name}", 10);
        try
        {
            op.Report(30, $"Loading {modelInfo.Name}");
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(modelInfo.Path, IdrakWorkloadKind.Text, isTinyOrFim: false, ct).ConfigureAwait(false);

            op.Report(60, "Generating");
            int maxTokens = Math.Clamp(request.MaxTokens, 16, 2048);
            float temperature = Math.Clamp(request.Temperature, 0f, 1.5f);
            string reply = request.ExpectJson
                ? await GenerateChatTextAsync(
                    model,
                    prompt.SystemPrompt,
                    prompt.UserPrompt,
                    maxTokens,
                    temperature,
                    draft: null,
                    stats => _telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, modelInfo.Name),
                    ct).ConfigureAwait(false)
                : await GenerateWithScriptGuardAsync(
                    model,
                    prompt.SystemPrompt,
                    prompt.UserPrompt,
                    referenceText: request.Prompt,
                    expectedScript: prompt.ExpectedScript,
                    maxTokens,
                    temperature,
                    draft: null,
                    ct,
                    alreadyComposed: true).ConfigureAwait(false);

            if (request.ExpectJson)
            {
                IdrakPluginBootstrapper.EnsureRegistered(_logger);
                JsonRepairResult? repaired = JsonRepairs.Parse(reply, JsonRepairs.Lenient);
                if (repaired?.Json is not null)
                {
                    reply = repaired.Json.ToJsonString();
                }
            }

            op.Complete("Done");
            return string.IsNullOrWhiteSpace(reply)
                ? AiResult<string>.Fail("The model returned an empty reply.")
                : AiResult<string>.Ok(reply.Trim());
        }
        catch (OperationCanceledException)
        {
            op.Fail("Cancelled");
            return AiResult<string>.Fail("Generation was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak GenerateAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Generation failed: {ex.Message}");
        }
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
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(modelInfo.Path, IdrakWorkloadKind.Text, isTinyOrFim: false, ct).ConfigureAwait(false);
            IDraftModel? draft = await TryResolveDraftGeneratorAsync(modelInfo, model, ct).ConfigureAwait(false);

            op.Report(60, "Generating summary");
            string systemPrompt = "You are a concise, accurate assistant. Preserve the original language (Arabic or English) and produce a clear bulleted summary.";
            string userPrompt = $"Summarize the following notes clearly as concise bullet points:\n\n{TrimForPrompt(combined, 12000)}";

            string reply = await GenerateWithScriptGuardAsync(
                model,
                systemPrompt,
                userPrompt,
                referenceText: combined,
                expectedScript: null,
                maxTokens: 512,
                temperature: 0.25f,
                draft,
                ct).ConfigureAwait(false);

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
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(modelInfo.Path, IdrakWorkloadKind.Text, isTinyOrFim: false, ct).ConfigureAwait(false);
            IDraftModel? draft = await TryResolveDraftGeneratorAsync(modelInfo, model, ct).ConfigureAwait(false);

            op.Report(60, "Rewriting text");
            string systemPrompt = "You rewrite user notes strictly following the given instruction. Return only the rewritten text without extra commentary.";
            string userPrompt = $"Instruction: {instruction.Trim()}\n\nText:\n{TrimForPrompt(text, 12000)}";

            string reply = await GenerateWithScriptGuardAsync(
                model,
                systemPrompt,
                userPrompt,
                referenceText: text,
                expectedScript: null,
                maxTokens: 768,
                temperature: 0.3f,
                draft,
                ct).ConfigureAwait(false);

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
    public Task<AiResult<string>> CompleteMiddleAsync(
        string prefix,
        string suffix,
        string? languageHint = null,
        CancellationToken ct = default) =>
        CompleteMiddleAsync(prefix, suffix, languageHint, neighborSnippets: null, useKeepCache: false, ct);

    /// <inheritdoc />
    public async Task<AiResult<string>> CompleteMiddleAsync(
        string prefix,
        string suffix,
        string? languageHint,
        IReadOnlyList<FimContextSnippet>? neighborSnippets,
        bool useKeepCache = false,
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
            bool isTiny = modelInfo.Role == IdrakModelRole.FillInMiddle;
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(modelInfo.Path, IdrakWorkloadKind.Text, isTinyOrFim: isTiny, ct).ConfigureAwait(false);
            int ctxLength = Math.Min(4096, model.MaxPositions);
            IDraftModel? draft = await TryResolveDraftGeneratorAsync(modelInfo, model, ct).ConfigureAwait(false);

            op.Report(60, "Generating middle completion");
            if (model.Tokenizer is IPretrainedTokenizer pretrainedTokenizer
                && FillInMiddleFormats.Detect(pretrainedTokenizer) is { } formatName)
            {
                List<FillInMiddleSnippet> snippets = [];
                if (neighborSnippets is { Count: > 0 })
                {
                    foreach (FimContextSnippet s in neighborSnippets.Take(6))
                    {
                        if (!string.IsNullOrWhiteSpace(s.Content))
                        {
                            snippets.Add(new FillInMiddleSnippet(BuildSnippetPath(s.Title, s.LanguageHint), TrimForPrompt(s.Content, 2000)));
                        }
                    }
                }

                var fimContext = new FillInMiddleContext(pretrainedTokenizer, prefix ?? string.Empty, suffix ?? string.Empty)
                {
                    Path = BuildHintPath(languageHint),
                    Snippets = snippets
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
                        NumCtx = ctxLength,
                        Draft = draft
                    });

                (string generated, GenerationStats stats) = await RunFimWithCacheAsync(model, modelInfo.Path, ctxLength, fimPrompt.Text, options, useKeepCache, ct).ConfigureAwait(false);
                _telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, modelInfo.Name);
                op.Complete($"FIM ({formatName}) complete");
                return AiResult<string>.Ok(generated);
            }

            // Fallback when the loaded model's tokenizer lacks FIM special tokens.
            string neighborBlock = neighborSnippets is { Count: > 0 }
                ? "Connected neighbor cards:\n" + string.Join("\n---\n", neighborSnippets.Take(4).Select(s => $"[{s.Title}]\n{TrimForPrompt(s.Content, 800)}")) + "\n\n"
                : string.Empty;

            string fallbackPrompt = string.IsNullOrWhiteSpace(suffix)
                ? $"{neighborBlock}Complete the following {languageHint ?? "code"} continuation only (return only the completion):\n{prefix}"
                : $"{neighborBlock}Fill in the missing middle code between PREFIX and SUFFIX for {languageHint ?? "code"}. Return only the inserted code.\n\nPREFIX:\n{prefix}\n\nSUFFIX:\n{suffix}";

            string chatReply = await GenerateChatTextAsync(
                model,
                "You are a code completion engine. Output only the missing code with no markdown fences or explanation.",
                fallbackPrompt,
                maxTokens: 256,
                temperature: 0.2f,
                draft,
                stats => _telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, modelInfo.Name),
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
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(modelInfo.Path, IdrakWorkloadKind.Text, isTinyOrFim: false, ct).ConfigureAwait(false);
            IDraftModel? draft = await TryResolveDraftGeneratorAsync(modelInfo, model, ct).ConfigureAwait(false);

            op.Report(60, "Generating bullet points");
            string systemPrompt = "You generate concise, actionable bullet points in the same language as the topic (Arabic or English). Output one bullet per line starting with '- '. No intro or outro.";
            string userPrompt = $"Suggest up to {capped} concise bullet points for the topic:\n{title.Trim()}";

            string reply = await GenerateWithScriptGuardAsync(
                model,
                systemPrompt,
                userPrompt,
                referenceText: title,
                expectedScript: null,
                maxTokens: 320,
                temperature: 0.4f,
                draft,
                ct).ConfigureAwait(false);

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

    /// <inheritdoc />
    public async Task<AiResult<string>> TranslateAsync(
        string text,
        TranslationTargetLanguage targetLanguage = TranslationTargetLanguage.AutoFlip,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return AiResult<string>.Fail("Card has no text to translate.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableSmartSummariesAndRewrite)
        {
            return AiResult<string>.NotConfigured("Idrak");
        }

        bool sourceIsArabic = ScriptDriftGuard.IsPrimarilyArabic(text);
        bool translateToArabic = targetLanguage switch
        {
            TranslationTargetLanguage.Arabic => true,
            TranslationTargetLanguage.English => false,
            _ => !sourceIsArabic
        };

        string targetLabel = translateToArabic ? "Arabic" : "English";
        string expectedScript = translateToArabic ? "Arabic" : "Latin";

        // Prefer dedicated Seq2Seq (T5/mT5) translator when installed, else fall back to Chat model.
        DiscoveredIdrakModel? seq2SeqInfo = _modelLocator.FindSeq2SeqModel();
        if (seq2SeqInfo is not null)
        {
            using IOperationHandle seqOp = _operations.Begin($"Idrak Translate → {targetLabel}", seq2SeqInfo.Name, 10);
            try
            {
                seqOp.Report(35, $"Loading {seq2SeqInfo.Name}");
                PretrainedSeq2SeqModel seqModel = await _modelHost.GetOrLoadSeq2SeqAsync(seq2SeqInfo.Path, ct).ConfigureAwait(false);
                Seq2SeqGenerator generator = seqModel.CreateGenerator();
                string seqPrompt = $"translate {(sourceIsArabic ? "Arabic" : "English")} to {targetLabel}: {TrimForPrompt(text, 4000)}";
                var (seqText, _, seqStats) = await Task.Run(() =>
                    generator.Generate(seqPrompt, new GenerationOptions
                    {
                        NumBeams = 4,
                        NumPredict = 512,
                        Temperature = 0f
                    }, ct), ct).ConfigureAwait(false);

                _telemetry?.RecordGenerationMetrics(seqStats.TokensPerSecond, seq2SeqInfo.Name);
                string cleaned = seqText.Trim();
                if (!string.IsNullOrWhiteSpace(cleaned))
                {
                    seqOp.Complete($"Translated ({targetLabel})");
                    return AiResult<string>.Ok(cleaned);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Seq2Seq translation failed; falling back to Chat model.");
            }
        }

        DiscoveredIdrakModel? chatInfo = _modelLocator.FindChatModel();
        if (chatInfo is null)
        {
            return AiResult<string>.NotConfigured("Idrak (no local translation or chat model found)");
        }

        using IOperationHandle op = _operations.Begin($"Idrak Translate → {targetLabel}", chatInfo.Name, 10);
        try
        {
            op.Report(30, $"Loading {chatInfo.Name}");
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(chatInfo.Path, IdrakWorkloadKind.Text, isTinyOrFim: false, ct).ConfigureAwait(false);
            IDraftModel? draft = await TryResolveDraftGeneratorAsync(chatInfo, model, ct).ConfigureAwait(false);

            op.Report(60, $"Translating to {targetLabel}");
            string systemPrompt = translateToArabic
                ? "You are a precise bilingual translator. Translate the user's text into clear, natural Modern Standard Arabic. Return ONLY the Arabic translation with no commentary."
                : "You are a precise bilingual translator. Translate the user's text into clear, natural English. Return ONLY the English translation with no commentary.";

            string reply = await GenerateWithScriptGuardAsync(
                model,
                systemPrompt,
                TrimForPrompt(text, 10000),
                referenceText: null,
                expectedScript: expectedScript,
                maxTokens: 768,
                temperature: 0.2f,
                draft,
                ct).ConfigureAwait(false);

            op.Complete($"Translated ({targetLabel})");
            return string.IsNullOrWhiteSpace(reply)
                ? AiResult<string>.Fail("Translation returned empty output.")
                : AiResult<string>.Ok(reply.Trim());
        }
        catch (OperationCanceledException)
        {
            op.Fail("Translation cancelled");
            return AiResult<string>.Fail("Translation was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak TranslateAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Translation failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> CondenseTitleAsync(string text, int maxWords = 6, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return AiResult<string>.Fail("Card text is empty.");
        }

        AppSettings settings = _settingsService.Current;
        if (!settings.EnableAiFeatures || !settings.EnableSmartSummariesAndRewrite)
        {
            return AiResult<string>.NotConfigured("Idrak");
        }

        int cappedWords = Math.Clamp(maxWords, 2, 10);
        DiscoveredIdrakModel? seq2SeqInfo = _modelLocator.FindSeq2SeqModel();
        if (seq2SeqInfo is not null)
        {
            try
            {
                PretrainedSeq2SeqModel seqModel = await _modelHost.GetOrLoadSeq2SeqAsync(seq2SeqInfo.Path, ct).ConfigureAwait(false);
                Seq2SeqGenerator generator = seqModel.CreateGenerator();
                var (seqTitle, _, seqStats) = await Task.Run(() =>
                    generator.Generate($"summarize title ({cappedWords} words): {TrimForPrompt(text, 3000)}", new GenerationOptions
                    {
                        NumBeams = 4,
                        NumPredict = 32,
                        Temperature = 0f
                    }, ct), ct).ConfigureAwait(false);

                _telemetry?.RecordGenerationMetrics(seqStats.TokensPerSecond, seq2SeqInfo.Name);
                string trimmedSeq = CleanTitleLine(seqTitle);
                if (!string.IsNullOrWhiteSpace(trimmedSeq))
                {
                    return AiResult<string>.Ok(trimmedSeq);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Seq2Seq title condensing fell back to chat model.");
            }
        }

        DiscoveredIdrakModel? chatInfo = _modelLocator.FindChatModel();
        if (chatInfo is null)
        {
            return AiResult<string>.NotConfigured("Idrak (no local chat/text model found)");
        }

        using IOperationHandle op = _operations.Begin("Idrak Auto-Title", chatInfo.Name, 10);
        try
        {
            op.Report(35, $"Loading {chatInfo.Name}");
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(chatInfo.Path, IdrakWorkloadKind.Text, isTinyOrFim: false, ct).ConfigureAwait(false);

            op.Report(65, "Condensing title");
            string reply = await GenerateWithScriptGuardAsync(
                model,
                $"Generate a crisp title of {cappedWords} words or fewer in the same language as the input (Arabic or English). Return ONLY the title with no quotes or punctuation.",
                TrimForPrompt(text, 4000),
                referenceText: text,
                expectedScript: null,
                maxTokens: 32,
                temperature: 0.2f,
                draft: null,
                ct).ConfigureAwait(false);

            string title = CleanTitleLine(reply);
            op.Complete("Title generated");
            return string.IsNullOrWhiteSpace(title)
                ? AiResult<string>.Fail("Model did not return a title.")
                : AiResult<string>.Ok(title);
        }
        catch (OperationCanceledException)
        {
            op.Fail("Auto-title cancelled");
            return AiResult<string>.Fail("Auto-title generation was cancelled.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Idrak CondenseTitleAsync failed.");
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Auto-title failed: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> RewriteWithPresetAsync(string text, CardRewritePreset preset, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return AiResult<string>.Fail("Card text is empty.");
        }

        (string instruction, string? expectedScript) = preset switch
        {
            CardRewritePreset.FormalArabic => (
                "Rewrite this note in eloquent, formal Modern Standard Arabic (العربية الفصحى الرسمية), preserving all facts.",
                "Arabic"),
            CardRewritePreset.ExecutiveBullets => (
                "Rewrite this note as crisp executive bullet points (start each line with '• '), preserving the input language (Arabic or English).",
                null),
            CardRewritePreset.MarkdownTable => (
                "Restructure this note into a clean GitHub-flavored Markdown table (| Column | ... |) preserving the input language.",
                null),
            CardRewritePreset.ActionChecklist => (
                "Convert this note into an actionable checklist with one item per line starting with '- [ ] ', preserving the input language.",
                null),
            _ => ("Rewrite clearly and concisely.", null)
        };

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

        using IOperationHandle op = _operations.Begin($"Idrak Rewrite ({preset})", modelInfo.Name, 10);
        try
        {
            op.Report(30, $"Loading {modelInfo.Name}");
            PretrainedModel model = await _modelHost.GetOrLoadPretrainedAsync(modelInfo.Path, IdrakWorkloadKind.Text, isTinyOrFim: false, ct).ConfigureAwait(false);
            IDraftModel? draft = await TryResolveDraftGeneratorAsync(modelInfo, model, ct).ConfigureAwait(false);

            op.Report(60, $"Applying {preset}");
            string reply = await GenerateWithScriptGuardAsync(
                model,
                "You rewrite notes cleanly following the requested format and register. Output ONLY the rewritten content.",
                $"Instruction: {instruction}\n\nInput:\n{TrimForPrompt(text, 10000)}",
                referenceText: expectedScript is null ? text : null,
                expectedScript: expectedScript,
                maxTokens: 768,
                temperature: 0.25f,
                draft,
                ct).ConfigureAwait(false);

            op.Complete($"{preset} applied");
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
            _logger.LogError(ex, "Idrak RewriteWithPresetAsync failed for {Preset}.", preset);
            op.Fail(ex.Message, ex);
            return AiResult<string>.Fail($"Rewrite failed: {ex.Message}");
        }
    }

    internal static Task<string> GenerateChatTextAsync(
        PretrainedModel model,
        string systemPrompt,
        string userPrompt,
        int maxTokens,
        float temperature,
        CancellationToken ct) =>
        GenerateChatTextAsync(model, systemPrompt, userPrompt, maxTokens, temperature, draft: null, onStats: null, ct);

    internal static async Task<string> GenerateChatTextAsync(
        PretrainedModel model,
        string systemPrompt,
        string userPrompt,
        int maxTokens,
        float temperature,
        IDraftModel? draft,
        Action<GenerationStats>? onStats,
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
            NumCtx = ctxLength,
            Draft = draft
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
                if (response.Stats is not null)
                {
                    onStats?.Invoke(response.Stats);
                }

                return response.Message?.Content ?? string.Empty;
            }

            string rawPrompt = $"{systemPrompt}\n\n{userPrompt}\n\nResponse:\n";
            var (text, _, stats) = await generator.GenerateAsync(rawPrompt, options, ct).ConfigureAwait(false);
            onStats?.Invoke(stats);
            return text;
        }
        finally
        {
            generator.ReleaseCache();
        }
    }

    private async Task<string> GenerateWithScriptGuardAsync(
        PretrainedModel model,
        string systemPrompt,
        string userPrompt,
        string? referenceText,
        string? expectedScript,
        int maxTokens,
        float temperature,
        IDraftModel? draft,
        CancellationToken ct,
        bool alreadyComposed = false)
    {
        if (!alreadyComposed)
        {
            // Pad persona (L3.26). A task that fixes the output script (translation, formal-Arabic rewrite) keeps its
            // language; otherwise the persona's language becomes the expected script for the drift guard.
            AiComposedPrompt composed = _prompts.ComposeSystem(
                systemPrompt,
                expectedScript is null ? AiPromptKind.Prose : AiPromptKind.LanguageFixed);
            systemPrompt = composed.SystemPrompt;
            expectedScript ??= composed.ExpectedScript;
        }

        string reply = await GenerateChatTextAsync(
            model,
            systemPrompt,
            userPrompt,
            maxTokens,
            temperature,
            draft,
            stats => _telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, model.Folder),
            ct).ConfigureAwait(false);

        ScriptDriftReport drift = ScriptDriftGuard.CheckDrift(reply, referenceText, expectedScript);
        if (!drift.HasUnexpectedDrift)
        {
            return reply;
        }

        _logger.LogInformation("ScriptDriftGuard triggered: {Warning}; nudging regeneration.", drift.WarningMessage);
        string nudgeTarget = expectedScript ?? (ScriptDriftGuard.IsPrimarilyArabic(referenceText) ? "Arabic" : "English");
        string nudgedReply = await GenerateChatTextAsync(
            model,
            $"{systemPrompt} IMPORTANT: Write prose strictly in {nudgeTarget} script only; avoid {drift.UnexpectedScript} characters.",
            userPrompt,
            maxTokens,
            Math.Min(temperature, 0.2f),
            draft,
            stats => _telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, model.Folder),
            ct).ConfigureAwait(false);

        ScriptDriftReport secondCheck = ScriptDriftGuard.CheckDrift(nudgedReply, referenceText, expectedScript);
        return secondCheck.HasUnexpectedDrift
            ? ScriptDriftGuard.StripUnexpectedScriptRuns(nudgedReply, secondCheck)
            : nudgedReply;
    }

    private async Task<(string Generated, GenerationStats Stats)> RunFimWithCacheAsync(
        PretrainedModel model,
        string modelPath,
        int ctxLength,
        string promptText,
        GenerationOptions options,
        bool useKeepCache,
        CancellationToken ct)
    {
        if (!useKeepCache)
        {
            TextGenerator transient = model.CreateGenerator(contextLength: ctxLength);
            transient.KeepCache = false;
            try
            {
                var (text, _, stats) = await transient.GenerateAsync(promptText, options, ct).ConfigureAwait(false);
                return (text, stats);
            }
            finally
            {
                transient.ReleaseCache();
            }
        }

        await _fimCacheGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string key = $"{Path.GetFullPath(modelPath)}|{ctxLength}";
            if (_cachedFimGenerator is null || !string.Equals(_cachedFimModelKey, key, StringComparison.OrdinalIgnoreCase))
            {
                _cachedFimGenerator?.ReleaseCache();
                _cachedFimGenerator = model.CreateGenerator(contextLength: ctxLength);
                _cachedFimGenerator.KeepCache = true;
                _cachedFimModelKey = key;
            }

            var (text, _, stats) = await _cachedFimGenerator.GenerateAsync(promptText, options, ct).ConfigureAwait(false);
            return (text, stats);
        }
        finally
        {
            _fimCacheGate.Release();
        }
    }

    private async Task<IDraftModel?> TryResolveDraftGeneratorAsync(
        DiscoveredIdrakModel targetInfo,
        PretrainedModel targetModel,
        CancellationToken ct)
    {
        AppSettings settings = _settingsService.Current;
        if (!settings.EnableSpeculativeDecoding)
        {
            return null;
        }

        DiscoveredIdrakModel? draftInfo = _modelLocator.FindDraftModelFor(targetInfo, settings.SpeculativeDraftModelName);
        if (draftInfo is null)
        {
            return null;
        }

        if (targetModel.Tokenizer is null)
        {
            return null;
        }

        try
        {
            PretrainedModel draftModel = await _modelHost.GetOrLoadPretrainedAsync(
                draftInfo.Path,
                IdrakWorkloadKind.Text,
                isTinyOrFim: true,
                ct).ConfigureAwait(false);

            TextGenerator draftGenerator = draftModel.CreateGenerator(contextLength: Math.Min(4096, draftModel.MaxPositions));
            string? refusal = SpeculativeDecoding.Refusal(targetModel.Tokenizer, draftGenerator);
            if (refusal is not null)
            {
                _logger.LogDebug("Skipping speculative draft '{Draft}': {Reason}", draftInfo.Name, refusal);
                draftGenerator.ReleaseCache();
                return null;
            }

            return draftGenerator;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not prepare speculative draft model '{Draft}'.", draftInfo.Name);
            return null;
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

    private static string CleanTitleLine(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string firstLine = raw.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? raw;
        return firstLine.Trim().Trim('"', '\'', '«', '»', '*', '#', '`', '.', ':', '—', '-').Trim();
    }

    private static string BuildSnippetPath(string title, string? languageHint)
    {
        string safeName = new string(title.Where(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-').ToArray());
        if (string.IsNullOrWhiteSpace(safeName))
        {
            safeName = "neighbor";
        }

        string ext = languageHint?.Trim().ToLowerInvariant() switch
        {
            "c#" or "csharp" or "cs" => "cs",
            "python" or "py" => "py",
            "typescript" or "ts" => "ts",
            "javascript" or "js" => "js",
            "sql" => "sql",
            "xaml" or "xml" => "xaml",
            _ => "txt"
        };

        return $"neighbors/{safeName}.{ext}";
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
