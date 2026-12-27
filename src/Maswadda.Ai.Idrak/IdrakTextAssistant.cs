using System.Text.RegularExpressions;
using Idrak.Abstraction.Generation;
using Idrak.Generation;
using Idrak.Models;
using Idrak.Text;
using Maswadda.Application.Ai;
using Maswadda.Application.Ai.Prompts;
using Idrak.Text.Abstractions;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Text features on the user's chat model (L1.03-L1.05, R4): summarize, rewrite and its presets, bullet suggestions,
/// AR↔EN translation and auto-title, each script-guarded (L1.04); and fill-in-the-middle code completion (L1.01) on a
/// fill-in-the-middle coder model only, its output cut at the end tokens and cleaned of reasoning and fences. Translation and
/// titles always use the chat model (encoder-decoder T5 models are never used).
/// </summary>
public sealed partial class IdrakTextAssistant :
    IdrakAiServiceBase,
    IAiTextAssistant,
    IFillInTheMiddlePort,
    IBulletSuggestionPort,
    ICardLanguagePort,
    IDisposable
{
    private readonly SemaphoreSlim _fimCacheGate = new(1, 1);
    private PretrainedModel? _fimModel;
    private TextGenerator? _fimGenerator;

    public IdrakTextAssistant(IdrakAiContext ai)
        : base(ai)
    {
        Ai.Host.ModelUnloaded += OnModelUnloaded;
    }

    /// <inheritdoc />
    public AiTextModelStatus GetTextModelStatus()
    {
        AiFeatureReadiness readiness = Ai.Readiness.Check(AiFeatureId.AskMaswadda);
        return readiness.CanRun
            ? new AiTextModelStatus(true, readiness.ModelName, readiness.Message)
            : AiTextModelStatus.Unavailable(readiness.Message);
    }

    /// <inheritdoc />
    public Task<AiResult<string>> GenerateAsync(AiTextRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            return Task.FromResult(AiResult<string>.Fail("The request is empty."));
        }

        return RunAsync(AiFeatureId.AskMaswadda, request.OperationName, async run =>
        {
            // The same single prompt path: the request (persona, task, context) is composed once here.
            AiComposedPrompt prompt = Ai.Prompts.Compose(request);
            int maxTokens = Math.Clamp(request.MaxTokens, 16, request.Think ? 2048 : 1024);
            float temperature = Math.Clamp(request.Temperature, 0f, 1.5f);
            string reply;
            if (request.ExpectJson)
            {
                using ModelLease<PretrainedModel> lease = await run.LeaseTextAsync(request.ModelPath).ConfigureAwait(false);
                run.Report(50, "Generating");
                (reply, string? reason) = await GenerateReplyAsync(
                    lease.Model, lease.Name, prompt.SystemPrompt, prompt.UserPrompt, maxTokens, temperature, run.Token, preview: ReasoningPreview.Of(request.Preview), think: request.Think).ConfigureAwait(false);
                if (request.Think && reason == "length" && string.IsNullOrWhiteSpace(reply))
                {
                    return AiResult<string>.Fail($"{lease.Name} was still thinking when its room for a reply ended.");
                }

                if (JsonRepairs.Parse(reply)?.Json is { } json)
                {
                    reply = json.ToJsonString();
                }
            }
            else
            {
                reply = await run.ChatAsync(prompt.SystemPrompt, prompt.UserPrompt, maxTokens, temperature,
                    referenceText: request.Prompt, expectedScript: prompt.ExpectedScript, personaKind: null, preview: request.Preview, modelPath: request.ModelPath).ConfigureAwait(false);
            }

            return NonEmpty(reply, "The model returned an empty reply.");
        }, ct, hasOwnModel: request.ModelPath is not null);
    }

    /// <inheritdoc />
    public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
        SummarizeAsync(texts, preview: null, ct);

    /// <inheritdoc />
    public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, IProgress<string>? preview, CancellationToken ct = default) =>
        SummarizeAsync(texts, modelPath: null, preview, ct);

    /// <summary>The same summary; <paramref name="modelPath"/> is an installed model to use instead of the one from Settings.</summary>
    internal Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, string? modelPath, IProgress<string>? preview, CancellationToken ct)
    {
        string combined = string.Join(Environment.NewLine + Environment.NewLine, (texts ?? []).Where(t => !string.IsNullOrWhiteSpace(t)));
        if (string.IsNullOrWhiteSpace(combined))
        {
            return Task.FromResult(AiResult<string>.Fail("There is no text to summarize."));
        }

        return RunAsync(AiFeatureId.Summarize, null, async run =>
        {
            string reply = await run.ChatAsync(
                "You are a concise, accurate assistant. Preserve the original language (Arabic or English) and produce a clear bulleted summary.",
                $"Summarize the following notes clearly as concise bullet points:\n\n{combined}",
                maxTokens: 512,
                temperature: 0.25f,
                referenceText: combined,
                preview: preview,
                modelPath: modelPath).ConfigureAwait(false);
            return NonEmpty(reply, "The model returned an empty summary.");
        }, ct, hasOwnModel: modelPath is not null);
    }

    /// <inheritdoc />
    public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default) =>
        RewriteAsync(text, instruction, preview: null, ct);

    /// <inheritdoc />
    public Task<AiResult<string>> RewriteAsync(string text, string instruction, IProgress<string>? preview, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult(AiResult<string>.Fail("There is no text to rewrite."));
        }

        if (string.IsNullOrWhiteSpace(instruction))
        {
            return Task.FromResult(AiResult<string>.Fail("Say how to rewrite the text."));
        }

        return RunAsync(AiFeatureId.Rewrite, null, async run =>
        {
            string reply = await run.ChatAsync(
                "You rewrite user notes strictly following the given instruction. Return only the rewritten text without extra commentary.",
                $"Instruction: {instruction.Trim()}\n\nText:\n{text}",
                maxTokens: 768,
                temperature: 0.3f,
                referenceText: text,
                preview: preview).ConfigureAwait(false);
            return NonEmpty(reply, "The model returned an empty rewrite.");
        }, ct);
    }

    /// <inheritdoc />
    public Task<AiResult<string>> CompleteMiddleAsync(string prefix, string suffix, string? languageHint = null, CancellationToken ct = default) =>
        CompleteMiddleAsync(prefix, suffix, languageHint, neighborSnippets: null, useKeepCache: false, ct);

    /// <inheritdoc />
    public Task<AiResult<string>> CompleteMiddleAsync(
        string prefix,
        string suffix,
        string? languageHint,
        IReadOnlyList<FimContextSnippet>? neighborSnippets,
        bool useKeepCache = false,
        CancellationToken ct = default) =>
        CompleteMiddleAsync(prefix, suffix, languageHint, neighborSnippets, useKeepCache, preview: null, ct);

    /// <inheritdoc />
    public Task<AiResult<string>> CompleteMiddleAsync(
        string prefix,
        string suffix,
        string? languageHint,
        IReadOnlyList<FimContextSnippet>? neighborSnippets,
        bool useKeepCache,
        IProgress<string>? preview,
        CancellationToken ct = default) =>
        RunAsync(AiFeatureId.CodeCompletion, null, async run =>
        {
            using ModelLease<PretrainedModel> lease = await run.LeaseTextAsync().ConfigureAwait(false);
            PretrainedModel model = lease.Model;
            if (model.Tokenizer is not IPretrainedTokenizer tokenizer || FillInMiddleFormats.Detect(tokenizer, IdrakFamilies.FillInMiddle) is not { } format)
            {
                RecommendedModel coder = RecommendedModels.StarterFor(AiModelSlot.Coder)!;
                return AiResult<string>.NotConfigured(
                    $"Code completion (FIM) is off: {lease.Name} has no fill-in-the-middle tokens. "
                    + $"Download {coder.DisplayName} ({AiGuidance.FormatBytes(coder.ApproxDownloadBytes)}) in {AiGuidance.SettingsPath}.")
                    with { MissingModelKey = coder.Key };
            }

            List<FillInMiddleSnippet> snippets =
            [
                .. (neighborSnippets ?? [])
                    .Where(s => !string.IsNullOrWhiteSpace(s.Content))
                    .Take(4)
                    .Select(s => new FillInMiddleSnippet(BuildSnippetPath(s.Title, s.LanguageHint), Trim(s.Content, 1500)))
            ];
            var context = new FillInMiddleContext(tokenizer, prefix ?? string.Empty, suffix ?? string.Empty)
            {
                Path = BuildHintPath(languageHint),
                Snippets = snippets
            };
            IFillInMiddlePrompt prompt = format.Create(context);
            int ctx = Math.Min(IdrakModelHost.ContextLength, model.MaxPositions);
            GenerationOptions options = FillInMiddleFormats.Options(prompt, new GenerationOptions
            {
                Temperature = 0.2f,
                TopK = 20,
                TopP = 0.95f,
                RepeatPenalty = 1.05f,
                NumPredict = 160,
                NumCtx = ctx
            });

            run.Report(50, $"Completing ({format})");
            (string raw, GenerationStats stats) = await GenerateFimAsync(model, prompt.Text, options, useKeepCache, preview, run.Token).ConfigureAwait(false);
            Ai.Telemetry?.RecordGenerationMetrics(stats.TokensPerSecond, lease.Name);
            string middle = ModelOutputCleaner.CleanFim(raw);
            return string.IsNullOrWhiteSpace(middle)
                ? AiResult<string>.Fail("The coder model returned no code for this spot.")
                : AiResult<string>.Ok(middle);
        }, ct);

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<string>>> SuggestBulletsAsync(string title, int maxItems = 6, CancellationToken ct = default) =>
        SuggestBulletsAsync(title, maxItems, preview: null, ct);

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<string>>> SuggestBulletsAsync(string title, int maxItems, IProgress<string>? preview, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return Task.FromResult(AiResult<IReadOnlyList<string>>.Fail("Give the card a title first."));
        }

        int capped = Math.Clamp(maxItems, 1, 15);
        return RunAsync(AiFeatureId.SuggestBullets, title.Trim(), async run =>
        {
            string reply = await run.ChatAsync(
                "You generate concise, actionable bullet points in the same language as the topic (Arabic or English). Output one bullet per line starting with '- '. No intro or outro.",
                $"Suggest up to {capped} concise bullet points for the topic:\n{title.Trim()}",
                maxTokens: 320,
                temperature: 0.4f,
                referenceText: title,
                preview: preview).ConfigureAwait(false);
            IReadOnlyList<string> bullets = ParseBullets(reply, capped);
            return bullets.Count == 0
                ? AiResult<IReadOnlyList<string>>.Fail("The model did not return any bullet points.")
                : AiResult<IReadOnlyList<string>>.Ok(bullets);
        }, ct);
    }

    /// <inheritdoc />
    public Task<AiResult<string>> TranslateAsync(string text, TranslationTargetLanguage targetLanguage = TranslationTargetLanguage.AutoFlip, CancellationToken ct = default) =>
        TranslateAsync(text, targetLanguage, preview: null, ct);

    /// <inheritdoc />
    public Task<AiResult<string>> TranslateAsync(string text, TranslationTargetLanguage targetLanguage, IProgress<string>? preview, CancellationToken ct = default) =>
        TranslateAsync(text, targetLanguage, modelPath: null, maxTokens: 768, preview, ct);

    /// <summary>The same translation, of up to <paramref name="maxTokens"/> tokens; <paramref name="modelPath"/> is an installed model to use instead of the one from Settings.</summary>
    internal Task<AiResult<string>> TranslateAsync(
        string text, TranslationTargetLanguage targetLanguage, string? modelPath, int maxTokens, IProgress<string>? preview, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult(AiResult<string>.Fail("The card has no text to translate."));
        }

        bool toArabic = targetLanguage switch
        {
            TranslationTargetLanguage.Arabic => true,
            TranslationTargetLanguage.English => false,
            _ => !ScriptDriftGuard.IsPrimarilyArabic(text)
        };
        string target = toArabic ? "Arabic" : "English";
        return RunAsync(AiFeatureId.Translate, $"→ {target}", async run =>
        {
            string system = toArabic
                ? "You are a precise bilingual translator. Translate the user's text into clear, natural Modern Standard Arabic. Return ONLY the Arabic translation with no commentary."
                : "You are a precise bilingual translator. Translate the user's text into clear, natural English. Return ONLY the English translation with no commentary.";
            string reply = await run.ChatAsync(
                system, text, maxTokens, temperature: 0.2f, expectedScript: toArabic ? "Arabic" : "Latin", preview: preview, modelPath: modelPath).ConfigureAwait(false);
            return NonEmpty(reply, "The translation came back empty.");
        }, ct, hasOwnModel: modelPath is not null);
    }

    /// <inheritdoc />
    public Task<AiResult<string>> CondenseTitleAsync(string text, int maxWords = 6, CancellationToken ct = default) =>
        CondenseTitleAsync(text, maxWords, preview: null, ct);

    /// <inheritdoc />
    public Task<AiResult<string>> CondenseTitleAsync(string text, int maxWords, IProgress<string>? preview, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult(AiResult<string>.Fail("The card has no text to title."));
        }

        int words = Math.Clamp(maxWords, 2, 10);
        return RunAsync(AiFeatureId.AutoTitle, null, async run =>
        {
            string reply = await run.ChatAsync(
                $"Generate a crisp title of {words} words or fewer in the same language as the input (Arabic or English). Return ONLY the title with no quotes or punctuation.",
                text,
                maxTokens: 32,
                temperature: 0.2f,
                referenceText: text,
                preview: preview).ConfigureAwait(false);
            string title = CleanTitleLine(reply);
            return string.IsNullOrWhiteSpace(title) ? AiResult<string>.Fail("The model did not return a title.") : AiResult<string>.Ok(title);
        }, ct);
    }

    /// <inheritdoc />
    public Task<AiResult<string>> RewriteWithPresetAsync(string text, CardRewritePreset preset, CancellationToken ct = default) =>
        RewriteWithPresetAsync(text, preset, preview: null, ct);

    /// <inheritdoc />
    public Task<AiResult<string>> RewriteWithPresetAsync(string text, CardRewritePreset preset, IProgress<string>? preview, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult(AiResult<string>.Fail("The card has no text to rewrite."));
        }

        (string instruction, string? expectedScript) = preset switch
        {
            CardRewritePreset.FormalArabic => ("Rewrite this note in eloquent, formal Modern Standard Arabic (العربية الفصحى الرسمية), preserving all facts.", "Arabic"),
            CardRewritePreset.ExecutiveBullets => ("Rewrite this note as crisp executive bullet points (start each line with '• '), preserving the input language (Arabic or English).", null),
            CardRewritePreset.MarkdownTable => ("Restructure this note into a clean GitHub-flavored Markdown table: a header row, a separator row (| --- |), then one row per item, preserving the input language.", null),
            CardRewritePreset.ActionChecklist => ("Convert this note into an actionable checklist with one item per line starting with '- [ ] ', preserving the input language.", null),
            _ => ("Rewrite clearly and concisely.", (string?)null)
        };

        return RunAsync(AiFeatureId.Rewrite, preset.ToString(), async run =>
        {
            string reply = await run.ChatAsync(
                "You rewrite notes cleanly following the requested format and register. Output ONLY the rewritten content.",
                $"Instruction: {instruction}\n\nInput:\n{text}",
                maxTokens: 768,
                temperature: 0.25f,
                referenceText: expectedScript is null ? text : null,
                expectedScript: expectedScript,
                preview: preview).ConfigureAwait(false);
            return NonEmpty(reply, "The model returned an empty rewrite.");
        }, ct);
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

    private async Task<(string Text, GenerationStats Stats)> GenerateFimAsync(
        PretrainedModel model,
        string prompt,
        GenerationOptions options,
        bool keepCache,
        IProgress<string>? preview,
        CancellationToken ct)
    {
        if (!keepCache)
        {
            return await IdrakFim.GenerateOnceAsync(model, prompt, options, ct, preview).ConfigureAwait(false);
        }

        // One kept generator per loaded coder: consecutive completions in the same card reuse the prompt's common prefix.
        await _fimCacheGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_fimGenerator is null || !ReferenceEquals(_fimModel, model))
            {
                _fimGenerator?.ReleaseCache();
                _fimGenerator = model.CreateGenerator();
                _fimModel = model;
            }

            return await IdrakFim.StreamAsync(_fimGenerator, prompt, options, preview, ct).ConfigureAwait(false);
        }
        finally
        {
            _fimCacheGate.Release();
        }
    }

    private void OnModelUnloaded(string path)
    {
        if (_fimModel is null || !_fimCacheGate.Wait(TimeSpan.FromSeconds(1)))
        {
            return;
        }

        try
        {
            _fimGenerator?.ReleaseCache();
            _fimGenerator = null;
            _fimModel = null;
        }
        finally
        {
            _fimCacheGate.Release();
        }
    }

    private static AiResult<string> NonEmpty(string reply, string emptyMessage) =>
        string.IsNullOrWhiteSpace(reply) ? AiResult<string>.Fail(emptyMessage) : AiResult<string>.Ok(reply.Trim());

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
        string safe = new([.. title.Where(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-')]);
        return $"neighbors/{(string.IsNullOrWhiteSpace(safe) ? "neighbor" : safe)}.{Extension(languageHint) ?? "txt"}";
    }

    private static string? BuildHintPath(string? languageHint) =>
        string.IsNullOrWhiteSpace(languageHint) ? null : $"scratch/snippet.{Extension(languageHint) ?? languageHint.Trim().ToLowerInvariant().TrimStart('.')}";

    private static string? Extension(string? languageHint) => languageHint?.Trim().ToLowerInvariant() switch
    {
        "c#" or "csharp" or "cs" => "cs",
        "python" or "py" => "py",
        "typescript" or "ts" => "ts",
        "javascript" or "js" => "js",
        "sql" => "sql",
        "xaml" or "xml" => "xaml",
        "json" => "json",
        "markdown" or "md" => "md",
        _ => null
    };

    private static string Trim(string text, int maxChars) => text.Length <= maxChars ? text : text[..maxChars];

    public void Dispose()
    {
        Ai.Host.ModelUnloaded -= OnModelUnloaded;
        _fimGenerator?.ReleaseCache();
        _fimCacheGate.Dispose();
    }

    [GeneratedRegex(@"^(?:[-*•]+|\d+[.)])\s+")]
    private static partial Regex BulletPrefixRegex();
}
