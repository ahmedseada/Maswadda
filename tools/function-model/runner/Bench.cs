using System.Diagnostics;
using System.Text.Json.Nodes;
using Idrak.Abstraction.Generation;
using Idrak.Abstraction.Retrieval;
using Idrak.Text.Generation;
using Maswadda.Ai.Idrak.PadAgent;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;

namespace Maswadda.FunctionModel;

/// <summary>One request on a made-up pad, with the product's own prompt, tools and way to show cards.</summary>
internal sealed class Bench : IPadAgentDesk, IToolRegistry
{
    private readonly IToolRegistry _pad;
    private readonly IToolRegistry _new;
    private readonly PadAgentTools _tools;
    private readonly JsonNode _row;
    private JsonNode _asked;
    private Guid[] _found;
    private readonly string[]? _offered;

    /// <param name="row">pad cards ("cards"), "mentions", "request", and optionally "found" (the order the search gives) and "tools" (the names offered).</param>
    public Bench(JsonNode row, JsonArray newTools, CancellationTokenSource stop)
    {
        _row = _asked = row;
        _offered = (row["tools"] as JsonArray)?.Select(t => (string)t!).ToArray();
        AgentCard[] cards = [.. ((JsonArray)row["cards"]!).Select((c, i) => new AgentCard(
            Id(i + 1), i + 1, (string)c!["type"]!, (string)c["title"]!, AgentText.Clean((string)c["type"]!, (string)c["text"]!), i % 4 * 300, i / 4 * 300, 260, 260)
        {
            Color = (string?)c["color"] ?? AgentCard.NoColor,
        })];
        Pad = new AgentPad([.. cards], [], cards.Length + 1);
        // No search is measured here: find_cards gives the cards of the small pad, in an order fixed for each request.
        _found = row["found"] is JsonArray order ? [.. order.Select(c => Id(Number((string)c!)))] : [.. Shuffled(cards.Select(c => c.Id), (int?)row["id"] ?? 0)];
        _tools = new PadAgentTools(this, (_, top, _) => Task.FromResult<IReadOnlyList<Guid>>([.. _found.Take(top)]), (text, _) => text, 1024, stop);
        _pad = _tools.Registry();
        ToolRegistryBuilder more = ToolRegistry.Create();
        foreach (JsonNode? tool in newTools)
        {
            string name = (string)tool!["name"]!;
            more.Add(name, (string)tool["description"]!, tool["parameters"]!.DeepClone(), (a, _) => Task.FromResult(Pretend(name, a)));
        }

        _new = more.Build();
    }

    public AgentPad Pad { get; private set; }

    /// <summary>Every call in order: name, arguments with the cards as c1, c2 and "new", and the error if it failed.</summary>
    public List<JsonObject> Calls { get; } = [];

    public IReadOnlyList<ToolDefinition> Definitions =>
        [.. _pad.Definitions.Concat(_new.Definitions).Where(d => _offered is null || _offered.Contains(d.Name))];

    public static Guid Id(int number) => new(number, 0, 0, new byte[8]);

    public static int Number(string card) => int.Parse(card.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>What the user message is (IdrakPadAgentService.PromptAsync, for a first request).</summary>
    public async Task<string> PromptAsync()
    {
        string cards = await _tools.ShowAsync([.. ((JsonArray)_asked["mentions"]!).Select(c => PadId(Number((string)c!)))], CancellationToken.None);
        string request = (string)_asked["request"]!;
        return cards.Length == 0 ? request : $"Mentioned cards:\n{cards}\n\nThe user's request: {request}";
    }

    /// <summary>The next request on the same pad.</summary>
    public void Next(JsonNode asked)
    {
        _asked = asked;
        _found = [.. ((JsonArray)asked["found"]!).Select(c => PadId(Number((string)c!)))];
    }

    // A card that was added has an id of its own.
    private Guid PadId(int number) => Pad.Cards.Find(c => c.Number == number)?.Id ?? Id(number);

    /// <summary>Runs the request; <paramref name="options"/> null for a script.</summary>
    public async Task<JsonObject> RunAsync(IChatModel model, bool? think, GenerationOptions? options, CancellationToken ct)
    {
        ConversationBuilder builder = Conversation.For(model).Messages([new ChatMessage("system", PadAgentTools.System)]).Tools(this).MaxToolRounds(6).Think(think);
        Conversation conversation = (options is null ? builder : builder.Options(options)).Build();
        var watch = Stopwatch.StartNew();
        string? problem = null;
        ConversationReply? reply = null;
        double first = 0;
        try
        {
            await foreach (ChatDelta _ in conversation.StreamAsync(await PromptAsync(), ct))
            {
                first = first == 0 && Calls.Count == 0 ? watch.Elapsed.TotalSeconds : first;
            }

            reply = conversation.LastReply;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            problem = ex.GetType().Name + ": " + ex.Message;
        }

        return new JsonObject
        {
            ["id"] = _row["id"]?.DeepClone(), ["calls"] = new JsonArray([.. Calls]), ["answer"] = reply?.Message.Content ?? string.Empty,
            ["limit"] = reply?.ToolLimitReached ?? false, ["problem"] = problem, ["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 2),
            ["first"] = Math.Round(first, 2), ["rounds"] = reply?.Rounds ?? 0, ["prompt_tokens"] = reply?.Stats?.PromptTokens ?? 0
        };
    }

    public async Task<ToolResult> InvokeAsync(ToolCall call, CancellationToken cancellationToken = default)
    {
        bool isPad = _pad.Definitions.Any(d => d.Name == call.Name);
        ToolResult result = await (isPad ? _pad : _new).InvokeAsync(call, cancellationToken);
        Calls.Add(new JsonObject { ["name"] = call.Name, ["args"] = Named(call.Arguments), ["error"] = result.Error });
        return result;
    }

    public async Task<IReadOnlyList<ToolResult>> InvokeAsync(IReadOnlyList<ToolCall> calls, CancellationToken cancellationToken = default)
    {
        var results = new List<ToolResult>();
        foreach (ToolCall call in calls)
        {
            results.Add(await InvokeAsync(call, cancellationToken));
        }

        return results;
    }

    /// <summary>c1, c2 and "new" as the ids the model sees, or the other way round.</summary>
    public JsonObject Keyed(JsonObject arguments, int? added = null) => Map(arguments, c => c == "new" ? Key(added ?? Pad.Next) : c.Length > 1 && c[0] == 'c' && int.TryParse(c.AsSpan(1), out int n) ? Key(n) : c);

    private JsonObject Named(JsonObject arguments) => Map(arguments, k => Enumerable.Range(1, Count + 9).Where(n => Key(n) == k).Select(n => n > Count ? "new" : $"c{n}").FirstOrDefault() ?? k);

    private int Count => ((JsonArray)_row["cards"]!).Count;

    private static string Key(int number) => new AgentCard(Guid.Empty, number, "note", "", "", 0, 0, 0, 0).Key;

    private static JsonObject Map(JsonObject arguments, Func<string, string> map)
    {
        var copy = (JsonObject)arguments.DeepClone();
        foreach (string name in new[] { "card", "from", "to" })
        {
            if (copy[name] is JsonValue v && v.TryGetValue(out string? id))
            {
                copy[name] = map(id);
            }
        }

        if (copy["cards"] is JsonArray ids)
        {
            copy["cards"] = new JsonArray([.. ids.Select(i => (JsonNode?)map(i?.ToString() ?? string.Empty))]);
        }

        return copy;
    }

    // The new functions do nothing here. Only what a real one could refuse is checked: the cards.
    private string Pretend(string name, JsonObject a)
    {
        foreach (string id in ((a["cards"] as JsonArray)?.Select(c => c!.ToString()) ?? []).Concat(a["card"] is { } one ? [one.ToString()] : []))
        {
            if (Pad.Cards.Find(c => c.Key == id && _tools.Shown.Contains(c.Id)) is null)
            {
                throw new ToolFailedException($"There is no card with the id '{id}'. Use find_cards to get the id.");
            }
        }

        return name switch
        {
            "write_text" => "Done. The writer shows the text to the user.",
            "ai_card" => "Done. The user sees the result.",
            "search_pads" => "Done. The results are shown to the user.",
            _ => "Done."
        };
    }

    public static IEnumerable<T> Shuffled<T>(IEnumerable<T> items, int seed)
    {
        T[] list = [.. items];
        new Random(seed).Shuffle(list);
        return list;
    }

    public Task<AgentPad> ReadAsync(CancellationToken ct) => Task.FromResult(Pad);

    public Task<bool> AskAsync(AgentChange change, CancellationToken ct) => Task.FromResult((bool?)_asked["refuse"] != true);

    public Task<string?> ApplyAsync(AgentChange change, CancellationToken ct)
    {
        Pad = change.After;
        return Task.FromResult<string?>(null);
    }

    public void Report(string? stage)
    {
    }
}
