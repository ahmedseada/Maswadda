using Idrak.Models;
using Idrak.Text;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;

namespace Maswadda.Ai.Idrak;

/// <summary><see cref="IWritingHelpPort"/> on the user's chat model (Idrak's <c>ChatGenerator.StreamAsync</c>).</summary>
public sealed class IdrakWritingHelpService(IdrakAiContext ai) : IdrakAiServiceBase(ai), IWritingHelpPort
{
    // Room for the instructions and the chat template.
    private const int PromptReserve = 256;

    private const string CorrectEnglish =
        "You are a proofreader. Correct only the spelling, grammar and punctuation mistakes of the user's text, in the language it is written in. "
        + "Never translate it, answer it, shorten it or change its meaning, style, names, numbers, line breaks or formatting. "
        + "When nothing is wrong, return the text unchanged. Return ONLY the text.";

    private const string CorrectArabic =
        "أنت مدقق لغوي. صحّح الأخطاء الإملائية والنحوية وعلامات الترقيم فقط في نص المستخدم، ومنها الهمزات والتاء المربوطة والألف المقصورة. "
        + "لا تترجم النص ولا تجب عنه ولا تختصره، ولا تغيّر معناه أو أسلوبه أو الأسماء أو الأرقام أو الأسطر أو التنسيق. "
        + "إذا لم يكن فيه خطأ فأعده كما هو. أعد النص فقط.";

    /// <inheritdoc />
    public Task<AiResult<string>> CorrectAsync(string text, IProgress<string>? preview = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Task.FromResult(AiResult<string>.Fail("The card has no text to correct."));
        }

        string source = text.Trim();
        return RunAsync(AiFeatureId.CorrectWriting, null, async run =>
        {
            using ModelLease<PretrainedModel> lease = await run.LeaseTextAsync().ConfigureAwait(false);
            (int tokens, int context) = Measure(lease.Model, source);

            // The corrected text is about as long as the text; it must come back whole.
            int reply = tokens + tokens / 4 + 64;
            if (tokens + reply + PromptReserve > context || reply > context / 2)
            {
                return AiResult<string>.Fail($"This card is too long to correct in one go with {lease.Name} ({tokens:N0} tokens). Split it into smaller cards first.");
            }

            run.Report(50, "Correcting");
            string corrected = await GenerateGuardedAsync(
                lease.Model,
                lease.Name,
                ScriptDriftGuard.IsPrimarilyArabic(source) ? CorrectArabic : CorrectEnglish,
                source,
                referenceText: source,
                expectedScript: null,
                maxTokens: reply,
                temperature: 0f,
                run.Token,
                personaKind: null, // the pad persona must not change the user's style
                preview).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(corrected)
                ? AiResult<string>.Fail("The model returned an empty text.")
                : AiResult<string>.Ok(KeepLineEnds(source, corrected.Trim()));
        }, ct);
    }

    /// <summary>Chat models end lines with two spaces (a Markdown line break); that is no correction when the text has none.</summary>
    private static string KeepLineEnds(string source, string corrected) =>
        source.Contains("  \n", StringComparison.Ordinal) || source.Contains("  \r\n", StringComparison.Ordinal)
            ? corrected
            : string.Join('\n', corrected.Split('\n').Select(line => line.TrimEnd()));

    private static (int Tokens, int Context) Measure(PretrainedModel model, string text) =>
        (model.CreateGenerator().Tokenizer.Encode(text).Count, Math.Min(IdrakModelHost.ContextLength, model.MaxPositions));
}
