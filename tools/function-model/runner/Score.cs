using System.Text.Json.Nodes;
using Idrak.Abstraction.Generation;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Proposals;
using Maswadda.Application.Study;

namespace Maswadda.FunctionModel;

/// <summary>
/// The rule. A request is right when what it did is what the key does:
/// the pad ends the same (titles, texts, colours, places, lines, cards), whatever the order or the number of calls that got it there;
/// every new card fits the key (kind, words); an arrangement has the same cards and layout, in any order;
/// every call of another function has the same name and values, once each. Names of pads: small and big letters, quotes and the word "pad" do not count.
/// Times are the same when the app's own reader (DateWords) reads the same time from them. Calls that a tool refused did nothing and do not count.
/// A question is right when nothing was done, there is an answer, and it holds the fact asked for. find_cards may always be used.
/// "Right function" looks only at the names of the calls that worked; "right values" at the rest, among those with the right function.
/// </summary>
internal static class Score
{
    private static readonly DateTime Now = new(2027, 1, 4, 12, 0, 0);
    private static readonly string[] PadTools = ["add_card", "edit_card", "delete_card", "move_cards", "connect_cards", "color_cards", "arrange_cards", "set_task"];

    public static int Run(JsonNode[] requests, JsonNode[] log, JsonArray newTools, bool showWrong)
    {
        Dictionary<int, JsonNode> answers = log.GroupBy(r => (int)r["id"]!).ToDictionary(g => g.Key, g => g.Last());
        var rows = new List<(string Kind, bool Arabic, bool Function, bool Right, string Line)>();
        foreach (JsonNode request in requests)
        {
            if (!answers.TryGetValue((int)request["id"]!, out JsonNode? answer))
            {
                continue;
            }

            (bool function, bool right) = Judge(request, answer, newTools);
            string text = (string)request["request"]!;
            rows.Add(((string)request["kind"]!, text.Any(c => c is >= '\u0600' and <= '\u06ff'), function, right,
                $"{request["id"]} [{request["kind"]}] {(function ? "VALUES" : "FUNCTION")} {text}\n      did: {string.Join("; ", ((JsonArray)answer["calls"]!).Where(c => (string?)c!["name"] != "find_cards").Select(c => $"{c!["name"]}{Plain(c["args"])}{(c["error"] is null ? "" : " REFUSED")}"))} | says: {((string)answer["answer"]!).ReplaceLineEndings(" ")} {answer["problem"]}"));
        }

        string Of(Func<(string Kind, bool Arabic, bool Function, bool Right, string Line), bool> which) => $"{rows.Count(r => which(r) && r.Right)}/{rows.Count(which)}";
        int functions = rows.Count(r => r.Function);
        double[] seconds = [.. answers.Values.Select(a => (double)a["seconds"]!).Order()];
        Console.WriteLine($"right {Of(_ => true)}; English {Of(r => !r.Arabic)}, Arabic {Of(r => r.Arabic)}; right function {functions}/{rows.Count}, right values {rows.Count(r => r.Right)}/{functions}; "
            + $"seconds median {seconds[seconds.Length / 2]:0.0}, mean {seconds.Average():0.0}, longest {seconds[^1]:0.0}");
        Console.WriteLine(string.Join(", ", rows.Select(r => r.Kind).Distinct().Select(k => $"{k} {Of(r => r.Kind == k)}")));
        if (showWrong)
        {
            rows.Where(r => !r.Right).ToList().ForEach(r => Console.WriteLine(r.Line));
        }

        return 0;
    }

    /// <summary>Whether the functions are right, and whether everything is.</summary>
    public static (bool Function, bool Right) Judge(JsonNode request, JsonNode answer, JsonArray newTools)
    {
        List<JsonObject> did = [.. ((JsonArray)answer["calls"]!).Select(c => (JsonObject)c!).Where(c => c["error"] is null && (string)c["name"]! != "find_cards")];
        bool function = false;
        foreach (JsonNode? key in (JsonArray)request["keys"]!)
        {
            List<JsonObject> wanted = [.. ((JsonArray)key!).Select(c => (JsonObject)c!)];
            bool right = answer["problem"] is null && Same(request, wanted, did, newTools) && Says(request, (string)answer["answer"]!, wanted.Count == 0);
            if (right)
            {
                return (true, true);
            }

            function |= wanted.Select(c => (string)c["name"]!).ToHashSet().SetEquals(did.Select(c => (string)c["name"]!)) && (wanted.Count > 0 || Says(request, (string)answer["answer"]!, false, true));
        }

        return (function, false);
    }

    private static bool Says(JsonNode request, string answer, bool needsAnswer, bool anything = false) =>
        (!needsAnswer && !anything) || (answer.Trim().Length > 0 && (anything || Has(answer, (JsonArray)request["says"]!)));

    private static bool Same(JsonNode request, List<JsonObject> wanted, List<JsonObject> did, JsonArray newTools)
    {
        bool Is(JsonObject c, params string[] names) => names.Contains((string)c["name"]!);
        AgentPad want = Play(request, [.. wanted.Where(c => !Is(c, "add_card"))], wanted.Count(c => Is(c, "add_card")), newTools);
        AgentPad have = Play(request, did, 0, newTools);
        bool arranged = wanted.Concat(did).Any(c => Is(c, "arrange_cards"));
        int count = ((JsonArray)request["cards"]!).Count;
        List<AgentCard> newCards = [.. have.Cards.Where(c => c.Number > count)];
        List<JsonObject> adds = [.. wanted.Where(c => Is(c, "add_card"))];
        return want.Cards.Select(c => c.Number).Order().SequenceEqual(have.Cards.Select(c => c.Number).Order())
            && want.Cards.Where(c => c.Number <= count).All(w => have.Cards.Find(h => h.Number == w.Number) is { } h && w.Color == h.Color && Text(w.Title) == Text(h.Title)
                && Lines(w).SequenceEqual(Lines(h)) && (arranged || (w.X == h.X && w.Y == h.Y)))
            && Links(want).SetEquals(Links(have))
            && Pairs(adds, newCards, (key, card) => Fits(key["args"]!["type"], card.Type) && Has(card.Title + "\n" + card.Text, (JsonArray)key["args"]!["all"]!["has"]!))
            && Pairs(Others(wanted), Others(did), FitsCall);

        HashSet<(int, int)> Links(AgentPad pad) => [.. pad.Links.Select(l => (A: pad.Find(l.From)!.Number, B: pad.Find(l.To)!.Number)).Select(l => (Math.Min(l.A, l.B), Math.Max(l.A, l.B)))];

        // Folding two cards in one call or in two is the same.
        List<JsonObject> Others(List<JsonObject> calls) =>
        [
            .. calls.Where(c => !Is(c, PadTools) || Is(c, "arrange_cards")).SelectMany(c => Is(c, "fold_cards") && c["args"]!["cards"] is JsonArray cards
                ? cards.Select(card => new JsonObject { ["name"] = "fold_cards", ["args"] = new JsonObject { ["cards"] = new JsonArray(card!.DeepClone()), ["folded"] = c["args"]!["folded"]?.DeepClone() } }) : [c])
                .DistinctBy(c => c.ToJsonString())
        ];
    }

    // The pad after these calls, made by the product's own tools.
    private static AgentPad Play(JsonNode request, List<JsonObject> calls, int added, JsonArray newTools)
    {
        using var stop = new CancellationTokenSource();
        var bench = new Bench(request, newTools, stop);
        IToolRegistry tools = bench;
        void Do(string name, JsonObject arguments) => tools.InvokeAsync(new ToolCall(name, arguments)).GetAwaiter().GetResult();
        Do("find_cards", new JsonObject { ["query"] = "all" });
        for (int i = 0; i < added; i++)
        {
            Do("add_card", new JsonObject { ["type"] = "note", ["title"] = "new" });
        }

        foreach (JsonObject call in calls.Where(c => PadTools.Contains((string)c["name"]!)))
        {
            Do((string)call["name"]!, bench.Keyed((JsonObject)call["args"]!, ((JsonArray)request["cards"]!).Count + 1));
        }

        return bench.Pad;
    }

    private static bool Pairs<TKey, TDone>(List<TKey> wanted, List<TDone> did, Func<TKey, TDone, bool> fits)
    {
        List<TDone> left = [.. did];
        foreach (TKey key in wanted)
        {
            int at = left.FindIndex(d => fits(key, d));
            if (at < 0)
            {
                return false;
            }

            left.RemoveAt(at);
        }

        return left.Count == 0;
    }

    private static bool FitsCall(JsonObject key, JsonObject call)
    {
        string name = (string)key["name"]!;
        if (name != (string)call["name"]!)
        {
            return false;
        }

        JsonObject want = (JsonObject)key["args"]!, have = (JsonObject)call["args"]!;
        bool Free(string argument) => argument == "cards" && name == "write_text" || argument == "language" && (string?)want["action"] != "translate" && name == "ai_card";
        return want.All(w => have[w.Key] is { } h && Fits(w.Value, h, w.Key)) && have.All(h => want.ContainsKey(h.Key) || h.Value is null || h.Value.ToString().Length == 0 || Free(h.Key));
    }

    private static bool Fits(JsonNode? want, JsonNode? have, string argument = "")
    {
        switch (want)
        {
            case JsonObject rule when rule["has"] is JsonArray words:
                return Has(Plain(have), words);
            case JsonObject rule when rule["one"] is JsonArray values:
                return values.Any(v => Fits(v, have, argument));
            case JsonArray list:
                return have is JsonArray other && list.Select(Plain).ToHashSet().SetEquals(other.Select(Plain));
        }

        string w = Plain(want), h = Plain(have);
        return argument switch
        {
            "when" => DateWords.Read(w, Now) is { } a && DateWords.Read(h, Now) is { } b ? a == b : Text(h).Contains(Text(w), StringComparison.Ordinal) || Text(w).Contains(Text(h), StringComparison.Ordinal),
            "name" => Name(w) == Name(h),
            "minutes" => double.TryParse(h, System.Globalization.CultureInfo.InvariantCulture, out double minutes) && minutes == double.Parse(w, System.Globalization.CultureInfo.InvariantCulture),
            _ => string.Equals(w, h, StringComparison.OrdinalIgnoreCase)
        };
    }

    private static bool Has(string text, JsonArray words) => words.All(w => ((string)w!).Split('|').Any(o => Text(text).Contains(Text(o), StringComparison.Ordinal)));

    private static string Text(string text) => StudyText.Normalize(text);

    private static string Name(string name) => string.Join(' ', Text(name).Split(' ').Where(w => w is not ("pad" or "board" or "my" or "the" or "لوحه" or "اللوحه")));

    private static string Plain(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : node?.ToJsonString(new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) ?? string.Empty;

    private static IEnumerable<string> Lines(AgentCard card) => card.Lines.Select(l => card.Type == AgentText.Code ? string.Join(' ', l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        : (l.Contains("[x]", StringComparison.Ordinal) ? "x " : "") + Text(l.Replace("[x]", "", StringComparison.Ordinal))).Where(l => l.Length > 0);
}
