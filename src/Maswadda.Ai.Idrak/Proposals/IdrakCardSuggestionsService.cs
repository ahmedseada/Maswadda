using System.Text.Json.Nodes;
using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Application.Services;

namespace Maswadda.Ai.Idrak.Proposals;

/// <summary>"Suggest the right cards…" (W8) on the user's chat model.</summary>
public class IdrakCardSuggestionsService(IdrakAiContext ai) : IdrakProposalServiceBase(ai), ICardSuggestionsPort
{
    private const int MaxTokens = 900;
    private const int MaxCriteria = 4;

    private const string Rules =
        """
        Turn the user's note into cards. Use only these cards, and only when the note has what they need:
        reminder: something to do at a time. {"card":"reminder","text":"","when":""}
        contact: a person with a phone number or an email. {"card":"contact","name":"","phone":"","email":""}
        checklist: a list of things. {"card":"checklist","title":"","items":[]}
        table: things with the same kind of values, such as prices. {"card":"table","title":"","rows":[["header 1","header 2"],["",""]]}
        decision: two or more choices that are compared. {"card":"decision","title":"","options":[],"criteria":[]}
        Copy names, numbers and date words from the note. Never invent anything. Answer with JSON only; when nothing fits answer {"cards":[]}.
        """;

    // Small models answer in the language of the example, so there is one for each.
    private const string English =
        """
        Example note: "Phone Lina on Monday at 4, 0555 123 456. Pack the tent and the lamp. The bus is cheap but slow, the train is fast."
        Example answer: {"cards":[{"card":"reminder","text":"Phone Lina","when":"Monday at 4"},{"card":"contact","name":"Lina","phone":"0555 123 456","email":""},{"card":"checklist","title":"Pack","items":["Tent","Lamp"]},{"card":"decision","title":"Bus or train","options":["Bus","Train"],"criteria":["Price","Speed"]}]}
        """;

    private const string Arabic =
        """
        Example note: "كلم لينا يوم الاثنين الساعة 4 على 0555123456. جهز الخيمة والمصباح. الحافلة رخيصة لكنها بطيئة والقطار سريع."
        Example answer: {"cards":[{"card":"reminder","text":"مكالمة لينا","when":"يوم الاثنين الساعة 4"},{"card":"contact","name":"لينا","phone":"0555123456","email":""},{"card":"checklist","title":"التجهيز","items":["الخيمة","المصباح"]},{"card":"decision","title":"الحافلة أو القطار","options":["الحافلة","القطار"],"criteria":["السعر","السرعة"]}]}
        """;

    /// <inheritdoc />
    public Task<AiResult<IReadOnlyList<CardSuggestion>>> SuggestAsync(string note, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return Task.FromResult(AiResult<IReadOnlyList<CardSuggestion>>.Fail("The card has no text."));
        }

        return RunAsync(AiFeatureId.SuggestCards, null, async run =>
        {
            using ProposalChat chat = await OpenAsync(run).ConfigureAwait(false);
            string system = $"{Rules}\n{(ScriptDriftGuard.IsPrimarilyArabic(note) ? Arabic : English)}";
            var found = new List<CardSuggestion>();
            await ForEachPartAsync(run, chat, note, system, MaxTokens, progress, async part =>
            {
                var words = new NoteWords(part);
                found.AddRange(await AskListAsync(chat, system, $"Note:\n{part}", MaxTokens, entry => Read(entry, words)).ConfigureAwait(false));
            }).ConfigureAwait(false);

            List<CardSuggestion> cards = [.. found.DistinctBy(c => (c.Kind, c.Title.ToUpperInvariant()))];
            return cards.Count > 0
                ? AiResult<IReadOnlyList<CardSuggestion>>.Ok(cards)
                : AiResult<IReadOnlyList<CardSuggestion>>.Fail($"The model found nothing in this note for a reminder, contact, checklist, table or decision card. {TryAnother}");
        }, ct);
    }

    private static CardSuggestion? Read(JsonNode entry, NoteWords note) => TextOf(entry, "card", "type")?.ToUpperInvariant() switch
    {
        "REMINDER" => ReadReminder(entry, note),
        "CONTACT" => ReadContact(entry, note),
        "CHECKLIST" => ReadChecklist(entry, note),
        "TABLE" => ReadTable(entry, note),
        "DECISION" => ReadDecision(entry, note),
        _ => null
    };

    // Without date words of the note it is no reminder: models propose one for every noun.
    private static CardSuggestion? ReadReminder(JsonNode entry, NoteWords note) =>
        TextOf(entry, "text", "title") is { } text && note.HasAWordOf(text) && TextOf(entry, "when", "date") is { } when && note.Has(when) && !DateWords.IsOver(when)
            ? new CardSuggestion(SuggestedCardKind.Reminder, text) { When = when }
            : null;

    private static CardSuggestion? ReadContact(JsonNode entry, NoteWords note)
    {
        string? phone = TextOf(entry, "phone") is { } p && note.HasNumber(p) ? p : null;
        string? email = TextOf(entry, "email") is { } e && note.Has(e) ? e : null;
        return TextOf(entry, "name", "title") is { } name && note.Has(name) && (phone ?? email) is not null
            ? new CardSuggestion(SuggestedCardKind.Contact, name) { Phone = phone, Email = email }
            : null;
    }

    private static CardSuggestion? ReadChecklist(JsonNode entry, NoteWords note)
    {
        List<string> items = [.. Texts(entry, "items").Where(note.HasAWordOf)];
        return items.Count >= 2 ? new CardSuggestion(SuggestedCardKind.Checklist, TextOf(entry, "title") ?? "Checklist") { Items = items } : null;
    }

    // Two names are a choice; a third word for a criterion is not one of them.
    private static CardSuggestion? ReadDecision(JsonNode entry, NoteWords note)
    {
        List<string> options = [.. Texts(entry, "options").Where(o => note.Has(o) || note.HasAWordOf(o))];
        List<string> criteria = [.. Texts(entry, "criteria").Take(MaxCriteria)];
        return options.Count >= 2 && criteria.Count > 0
            ? new CardSuggestion(SuggestedCardKind.Decision, TextOf(entry, "title", "question") ?? string.Join(" / ", options)) { Items = options, Criteria = criteria }
            : null;
    }

    // A value that is not in the note becomes an empty cell; the header may be the model's own words.
    private static CardSuggestion? ReadTable(JsonNode entry, NoteWords note)
    {
        List<List<string>> rows = [.. (entry["rows"] as JsonArray ?? []).OfType<JsonArray>().Select(r => r.Select(c => TextOf(c) ?? string.Empty).ToList()).Where(r => r.Count > 0)];
        int columns = rows.Count == 0 ? 0 : rows.Max(r => r.Count);
        List<IReadOnlyList<string>> cells =
        [
            .. rows.Select((row, i) => (IReadOnlyList<string>)[.. Enumerable.Range(0, columns).Select(c => c >= row.Count || (i > 0 && !note.Has(row[c])) ? string.Empty : row[c])])
                .Where((row, i) => i == 0 || row.Any(c => c.Length > 0))
        ];
        return columns >= 2 && cells.Count >= 3
            ? new CardSuggestion(SuggestedCardKind.Table, TextOf(entry, "title") ?? "Table") { Rows = cells }
            : null;
    }

    private static IEnumerable<string> Texts(JsonNode entry, string name) =>
        (entry[name] as JsonArray ?? []).Select(n => TextOf(n) ?? TextOf(n, "text", "name", "item")).OfType<string>()
            .Select(t => t.ReplaceLineEndings(" ")).Distinct(StringComparer.OrdinalIgnoreCase);
}
