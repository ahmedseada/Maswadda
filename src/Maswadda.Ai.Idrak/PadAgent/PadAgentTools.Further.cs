using System.Globalization;
using System.Text.Json.Nodes;
using Idrak.Abstraction.Generation;
using Idrak.Abstraction.Retrieval;
using Idrak.Text.Retrieval;
using Idrak.Text.Retrieval.Abstractions;
using Maswadda.Application.Elements;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Application.Services;
using Maswadda.Application.Study;

namespace Maswadda.Ai.Idrak.PadAgent;

/// <summary>
/// The tools beyond the cards of the pad. Their names, texts and parameters are what the trained model learned
/// (tools/function-model/new-tools.json): a test compares them, and they must not differ in a letter.
/// </summary>
public sealed partial class PadAgentTools
{
    private const int MostNames = 8;

    private readonly List<AgentFound> _elsewhere = [];

    /// <summary>What the searches found on other pads.</summary>
    public IReadOnlyList<AgentFound> Elsewhere => _elsewhere;

    /// <summary>Something the user must hear, whatever the model answers: a date or a pad that was not understood, a text that was not written.</summary>
    public string? Notice { get; private set; }

    private static Change[] FurtherChanges { get; } =
    [
        new("write_text", "Hand a writing job to the writer: a mail, message, article, script, plan, invitation. Never write such a text yourself.",
            Schema(["request"], ("request", Text("what to write, in the user's words")), ("cards", CardIds("ids of cards the text is about"))),
            async (run, pad, a, ct) =>
            {
                string request = ((string)a["request"]!).Trim();
                IReadOnlyList<AgentCard> about = a["cards"] is JsonArray { Count: > 0 } ids ? run.Cards(pad, ids) : [];
                (string text, bool cut) = run.Written(await run.Reach.Writer.WriteAsync(request, string.Join('\n', about.Select(c => run.Fitted(c, about.Count))), ct).ConfigureAwait(false));
                AgentPad after = Added(pad, AgentText.Note, TitleFor(request), text);
                return new AgentChange(AgentAction.Write, pad, after, []) { Warning = cut ? "The text stops early: the model had no room for more." : null };
            }),
        new("ai_card", "Translate, summarize or explain one card.",
            Schema(["card", "action"], ("card", Text("card id")), ("action", Choice("translate", "summarize", "explain")), ("language", Choice("arabic", "english"))),
            async (run, pad, a, ct) =>
            {
                AgentCard card = run.Card(pad, a["card"]);
                if (string.IsNullOrWhiteSpace(card.Text))
                {
                    throw new ToolFailedException($"The card {card.Key} has no text.");
                }

                AgentAction action = (string)a["action"]! switch { "translate" => AgentAction.Translate, "summarize" => AgentAction.Summarize, _ => AgentAction.Explain };
                bool? arabic = (string?)a["language"] is { } language ? language == "arabic" : null;
                string text = run.Written(await run.Reach.Writer.ReadCardAsync(action, card.Text, arabic, ct).ConfigureAwait(false));
                if (action == AgentAction.Translate && card.Type == AgentText.Note)
                {
                    return new AgentChange(action, pad, pad.With(card with { Text = AgentText.Clean(card.Type, text) }), []) { Source = card };
                }

                // As the app's own Summarize and Explain Simply: a note beside the card, joined to it. A list is not replaced by a plain text.
                string title = action switch
                {
                    AgentAction.Summarize => "Summary: ",
                    AgentAction.Explain => ScriptDriftGuard.IsPrimarilyArabic(card.Text) ? "ببساطة: " : "Simply: ",
                    _ => "Translation: "
                } + card.Title;
                AgentPad after = Added(pad, AgentText.Note, title, text, out AgentCard made);
                return new AgentChange(action, pad, after with { Links = after.Links.Add((card.Id, made.Id)) }, []) { Source = card };
            }),
        new("create_pad", "Create a new pad.", Schema(["name"], ("name", Text("pad name"))),
            (run, pad, a, _) =>
            {
                string name = run.NameIn(pad, a);
                bool exists = pad.Pads.Any(p => Same(p.Title, name));
                return Task.FromResult(new AgentChange(AgentAction.CreatePad, pad, pad, []) { Name = name, Warning = exists ? "There is a pad with this name already. This makes a second one." : null });
            }),
        new("open_pad", "Open another pad.", Schema(["name"], ("name", Text("pad name"))),
            (run, pad, a, _) => Task.FromResult(new AgentChange(AgentAction.OpenPad, pad, pad, []) { Pad = run.PadNamed(pad, run.NameIn(pad, a)) })),
        new("rename_pad", "Give this pad a new name.", Schema(["name"], ("name", Text("new name"))),
            (run, pad, a, _) => Task.FromResult(new AgentChange(AgentAction.RenamePad, pad, pad, []) { Name = run.NameIn(pad, a) })),
        new("add_timer", "Start a countdown.", Schema(["minutes"], ("minutes", new JsonObject { ["type"] = "number" })),
            (_, pad, a, _) =>
            {
                TimeSpan length = TimeSpan.FromMinutes(Math.Clamp(double.Parse(a["minutes"]!.ToString(), CultureInfo.InvariantCulture), -1, 100_000));
                if (length < TimeSpan.FromSeconds(1) || length > TimeSpan.FromSeconds(TimerElementCore.MaxDurationSeconds))
                {
                    throw new ToolFailedException("A timer runs from 1 second to 24 hours. For a later time use add_reminder.");
                }

                length = TimeSpan.FromSeconds(Math.Round(length.TotalSeconds));
                return Task.FromResult(new AgentChange(AgentAction.Timer, pad, Added(pad, AgentTimes.Timer, "Timer", AgentTimes.Span(length)), []) { Length = length });
            }),
        new("add_reminder", "Remind the user of something at a time.",
            Schema(["text", "when"], ("text", Text("what to remember")), ("when", Text("the date and time in the user's own words")), ("repeat", Choice("daily", "weekdays", "weekly", "monthly"))),
            (run, pad, a, _) =>
            {
                string text = run.Said((string)a["text"]!, "what to remind of");
                ReadMoment when = run.When(pad, a);
                if (!when.HasTime)
                {
                    // The app's own hour for a reminder without one.
                    when = when with { Value = when.Value.AddHours(ReminderElementCore.MorningHour) };
                }

                run.ThrowIfOver(pad, when.Value, a);
                return Task.FromResult(new AgentChange(AgentAction.Reminder, pad, Added(pad, AgentTimes.Reminder, TitleFor(text), $"{text}\n{AgentTimes.Day(when with { HasTime = true })}"), [])
                {
                    Name = text, When = when
                });
            }),
        new("add_event", "Put an appointment in the calendar.",
            Schema(["title", "when"], ("title", Text("event title")), ("when", Text("the date and time in the user's own words"))),
            (run, pad, a, _) =>
            {
                string title = run.Said((string)a["title"]!, "the title");
                ReadMoment when = run.When(pad, a);
                run.ThrowIfOver(pad, when.HasTime ? when.Value : when.Value.AddDays(1), a);
                AgentCard? calendar = pad.Cards.Find(c => c.Type is AgentTimes.Calendar or "agenda");
                AgentPad after = calendar is null ? Added(pad, AgentTimes.Calendar, "Calendar", $"{AgentTimes.Day(when)}: {title}") : pad;
                return Task.FromResult(new AgentChange(AgentAction.Event, pad, after, []) { Name = title, When = when, Source = calendar });
            }),
        new(AgentAction.Fold, "fold_cards", "Fold cards to their title, or unfold them.", Schema(["cards", "folded"], ("cards", Ids()), ("folded", new JsonObject { ["type"] = "boolean" })),
            (run, pad, a) => run.Cards(pad, a["cards"]).Aggregate(pad, (p, c) => p.With(c with { Folded = (bool)a["folded"]! }))),
        new("set_theme", "Change the look of the app.", Schema(["theme"], ("theme", Choice("light", "dark", "dracula"))),
            (run, pad, a, _) =>
            {
                ThrowIfOnlyThePad(pad);
                return Task.FromResult(new AgentChange(AgentAction.Theme, pad, pad, []) { Name = (string)a["theme"]! });
            }),
        new("export_pad", "Save a picture of this pad as a PNG file.", Schema([]),
            (_, pad, _, _) =>
            {
                ThrowIfOnlyThePad(pad);
                return Task.FromResult(new AgentChange(AgentAction.Export, pad, pad, []));
            })
    ];

    private PadAgentReach Reach => reach ?? throw new InvalidOperationException("These tools were not offered.");

    // Idrak's search tool does the work; its definition gets the words the trained model learned for the query.
    private Tool SearchPads()
    {
        const string Name = "search_pads", Description = "Search all pads of the user, not only this one.";
        var labels = new Dictionary<string, string>();
        Tool search = RetrievalTools.Search(new AllPads(this, labels), Hits, Name, Description, c => labels[c.DocumentId]);
        return Tool.Create(Name, Description, Schema(["query"], ("query", Text("words to search"))), async (a, ct) => await search.InvokeAsync(a, ct).ConfigureAwait(false));
    }

    private sealed class AllPads(PadAgentTools run, Dictionary<string, string> labels) : IRetriever
    {
        public async ValueTask<IReadOnlyList<RetrievedChunk>> RetrieveAsync(string query, int top, CancellationToken cancellationToken = default)
        {
            AgentPad pad = run._pad = await run.PadAsync(cancellationToken).ConfigureAwait(false);
            ThrowIfOnlyThePad(pad);
            IReadOnlyList<HybridSearchHit> hits = await run.Reach.FindAnywhere(query, top, cancellationToken).ConfigureAwait(false);
            var found = new List<RetrievedChunk>();
            foreach (HybridSearchHit hit in hits.DistinctBy(h => h.ItemId))
            {
                string id = hit.ItemId.ToString("D");
                if (hit.BoardId == pad.Id)
                {
                    // A card of this pad is read from the pad, by the pad's rules, and can then be changed too.
                    if (pad.Find(hit.ItemId) is not { Findable: true } card)
                    {
                        continue;
                    }

                    card = run.Cut([card])[0];
                    labels[id] = $"{card.Key}, {card.Type}, on this pad";
                    Add($"{card.Title}\n{card.Text}");
                }
                else if (AgentText.IsReadable(hit.ItemType) && pad.Pads.FirstOrDefault(p => p.Id == hit.BoardId) is { } other)
                {
                    labels[id] = $"{AgentText.TypeOf(hit.ItemType)}, on the pad “{other.Title}”";
                    Add($"{hit.Title}\n{run.Fit(hit.Passage.Length > 0 ? hit.Passage : hit.Snippet, top)}");
                    if (run._elsewhere.TrueForAll(f => f.Card != hit.ItemId))
                    {
                        run._elsewhere.Add(new AgentFound(other, hit.ItemId, hit.Title));
                    }
                }

                if (found.Count == top)
                {
                    break;
                }

                void Add(string text) => found.Add(new RetrievedChunk(new Chunk(found.Count, id, 0, text), hits.Count - found.Count, null, null));
            }

            return found;
        }
    }

    private Task<AgentPad> PadAsync(CancellationToken ct) => desk.ReadAsync(ct);

    private string Fit(string text, int parts) => fit(text, Math.Max(room / parts, 32));

    private string Fitted(AgentCard card, int of) => (card with { Text = Fit(card.Text, of) }).Shown;

    private T Written<T>(AiResult<T> result)
    {
        if (result.IsSuccess)
        {
            Notice = null;
            return result.Value!;
        }

        Notice = result.Message;
        throw new ToolFailedException($"It was not written: {result.Message}");
    }

    private static AgentPad Added(AgentPad pad, string type, string title, string text) => Added(pad, type, title, text, out AgentCard _);

    private static AgentPad Added(AgentPad pad, string type, string title, string text, out AgentCard card)
    {
        card = new AgentCard(Guid.NewGuid(), pad.Next, type, title, AgentText.Clean(type, text), 0, 0, 0, 0);
        return pad with { Cards = pad.Cards.Add(card), Next = pad.Next + 1 };
    }

    // The first words of what was asked for.
    private static string TitleFor(string request)
    {
        const int Most = 60;
        string line = TitleOf(request) ?? "Text";
        return line.Length <= Most ? line : line[..(line.LastIndexOf(' ', Most) is > 20 and var end ? end : Most)] + "…";
    }

    private static void ThrowIfOnlyThePad(AgentPad pad)
    {
        if (pad.Pads.Count == 0)
        {
            throw new ToolFailedException("This works only in the main window of the app. Tell the user to ask there.");
        }
    }

    private string NameIn(AgentPad pad, JsonObject arguments)
    {
        ThrowIfOnlyThePad(pad);
        return Said((string)arguments["name"]!, "the name");
    }

    private string Said(string written, string what) => TitleOf(written) ?? throw new ToolFailedException($"Say {what}.");

    private static bool Same(string a, string b) => StudyText.Normalize(a) == StudyText.Normalize(b);

    // Only one pad can be meant, or the user is told which there are.
    private AgentPadName PadNamed(AgentPad pad, string name)
    {
        AgentPadName[] others = [.. pad.Pads.Where(p => p.Id != pad.Id)];
        AgentPadName[] meant = [.. others.Where(p => Same(p.Title, name))];
        string words = StudyText.Normalize(name);
        if (meant.Length == 0)
        {
            if (Same(pad.Title, name))
            {
                throw new ToolFailedException("This pad is open already.");
            }

            meant = [.. others.Where(p => words.Length > 1 && $" {StudyText.Normalize(p.Title)} ".Contains($" {words} ", StringComparison.Ordinal))];
        }

        if (meant is [var one])
        {
            Notice = null;
            return one;
        }

        string names = string.Join(", ", (meant.Length > 0 ? meant : others).Take(MostNames).Select(p => $"“{p.Title}”")) + ((meant.Length > 0 ? meant : others).Length > MostNames ? " and more" : string.Empty);
        Notice = meant.Length > 1 ? $"More than one pad can be “{name}”: {names}. Say which one, or open it in the sidebar."
            : others.Length == 0 ? "There is no other pad." : $"There is no pad “{name}”. There are: {names}.";
        throw new ToolFailedException(Notice + " Do not guess and do not create one: ask the user.");
    }

    private ReadMoment When(AgentPad pad, JsonObject arguments)
    {
        string words = (string)arguments["when"]!;
        ReminderRepeat repeat = (string?)arguments["repeat"] switch
        {
            "daily" => ReminderRepeat.Daily, "weekdays" => ReminderRepeat.Weekdays, "weekly" => ReminderRepeat.Weekly, "monthly" => ReminderRepeat.Monthly, _ => ReminderRepeat.None
        };
        if (DateWords.ReadWhen(words, pad.Now, repeat) is { } when)
        {
            Notice = null;
            return when;
        }

        Notice = $"“{words}” is not a clear time, so nothing was added. Say the day and the hour, such as “tomorrow at 5” or “غدا الساعة 5”.";
        throw new ToolFailedException($"“{words}” is not a clear time. Do not guess: ask the user for the day and the hour.");
    }

    private void ThrowIfOver(AgentPad pad, DateTime at, JsonObject arguments)
    {
        if (at <= pad.Now)
        {
            Notice = $"“{(string)arguments["when"]!}” is over already ({at.ToString("dddd, d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)}), so nothing was added. Say another time.";
            throw new ToolFailedException("That time is over already. Do not guess: ask the user for another time.");
        }
    }

    private static JsonObject CardIds(string description) =>
        new() { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = description };
}
