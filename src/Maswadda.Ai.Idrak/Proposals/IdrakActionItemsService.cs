using System.Text.Json.Nodes;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Application.Services;

namespace Maswadda.Ai.Idrak.Proposals;

/// <summary>"Find action items…" (W9) on the user's chat model.</summary>
public class IdrakActionItemsService(IdrakAiContext ai) : IdrakProposalServiceBase(ai), IActionItemsPort
{
    private const int MaxTokens = 900;

    private const string Rules =
        """
        List the action items of the user's note: what somebody still has to do. Leave out what is already done and what is only information.
        "what": the action, short, starting with a verb. "who": the person who does it, copied from the note, or "". "when": the date words, copied from the note, or "".
        Never invent a name or a date. Answer with JSON only; without action items answer {"items":[]}.
        """;

    // Small models answer in the language of the example, so there is one for each.
    private const string English =
        """
        Example note: "The budget is approved. Lina books the meeting room by Monday. Somebody must repair the printer."
        Example answer: {"items":[{"what":"Book the meeting room","who":"Lina","when":"Monday"},{"what":"Repair the printer","who":"","when":""}]}
        """;

    private const string Arabic =
        """
        Example note: "تمت الموافقة على الميزانية. لينا ستحجز القاعة يوم الاثنين. يجب إصلاح الطابعة."
        Example answer: {"items":[{"what":"حجز القاعة","who":"لينا","when":"يوم الاثنين"},{"what":"إصلاح الطابعة","who":"","when":""}]}
        """;

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<ActionItem>>> FindAsync(string note, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return Task.FromResult(AiResult<IReadOnlyList<ActionItem>>.Fail("The card has no text."));
        }

        return RunAsync(AiFeatureId.ActionItems, null, async run =>
        {
            using ProposalChat chat = await OpenAsync(run).ConfigureAwait(false);
            string example = ScriptDriftGuard.IsPrimarilyArabic(note) ? Arabic : English;
            string system = $"{Rules}\n{example}";
            var found = new List<ActionItem>();
            await ForEachPartAsync(run, chat, note, system, MaxTokens, progress, async part =>
            {
                var words = new NoteWords(part);
                found.AddRange(await AskListAsync(chat, system, $"Note:\n{part}", MaxTokens, entry => Read(entry, words)).ConfigureAwait(false));
            }).ConfigureAwait(false);

            List<ActionItem> items = [.. found.DistinctBy(i => i.What, StringComparer.OrdinalIgnoreCase)];
            return items.Count > 0
                ? AiResult<IReadOnlyList<ActionItem>>.Ok(items)
                : AiResult<IReadOnlyList<ActionItem>>.Fail($"The model found no action items in this note. {TryAnother}");
        }, ct);
    }

    private static ActionItem? Read(JsonNode entry, NoteWords note)
    {
        // An action that shares no word with the note is made up (often it is the example's).
        string? what = TextOf(entry) ?? TextOf(entry, "what", "action", "task", "text");
        if (what is null || !note.HasAWordOf(what))
        {
            return null;
        }

        // What happened yesterday is not still to be done.
        string? when = InNote(TextOf(entry, "when", "date"));
        return DateWords.IsOver(when) ? null : new ActionItem(what.ReplaceLineEndings(" "), InNote(TextOf(entry, "who", "person")), when);

        string? InNote(string? words) => note.Has(words) ? words : null;
    }
}
