using Maswadda.Application.Ai;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary><see cref="IWeekSummaryPort"/> on the user's chat model (Idrak's <c>ChatGenerator.StreamAsync</c>).</summary>
public sealed class IdrakWeekSummaryService(IdrakAiContext ai) : IdrakAiServiceBase(ai), IWeekSummaryPort
{
    private const string English =
        "You write the opening of a weekly report for the person who did the work. From the lists below write 3 or 4 short sentences in English: "
        + "what the week was about, what was finished and decided, and what is still open. "
        + "Use only the lists, and add no advice and no new facts. Never say that an open task is finished. Return only the sentences.";

    private const string Arabic =
        "أنت تكتب مقدمة تقرير أسبوعي للشخص الذي قام بالعمل. من القوائم التالية اكتب 3 أو 4 جمل قصيرة بالعربية: "
        + "عمّ كان الأسبوع، وما الذي اكتمل وما الذي تقرر، وما الذي ما زال مفتوحاً. "
        + "استخدم القوائم فقط، بلا نصائح وبلا معلومات جديدة. لا تقل عن مهمة مفتوحة إنها اكتملت. أعد الجمل فقط.";

    /// <inheritdoc />
    public Task<AiResult<string>> SummarizeAsync(string facts, bool arabic, IProgress<string>? preview = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(facts))
        {
            return Task.FromResult(AiResult<string>.Fail("There is nothing to summarize."));
        }

        return RunAsync(AiFeatureId.WeekSummary, null, async run =>
        {
            string summary = await run.ChatAsync(
                arabic ? Arabic : English,
                facts,
                maxTokens: 320,
                temperature: 0.2f,
                referenceText: facts,
                expectedScript: arabic ? "Arabic" : "Latin",
                preview: preview).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(summary)
                ? AiResult<string>.Fail("The model returned an empty summary.")
                : AiResult<string>.Ok(summary.Trim());
        }, ct);
    }
}
