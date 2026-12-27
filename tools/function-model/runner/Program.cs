using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.PadAgent;
using Maswadda.FunctionModel;

// tools                                    writes every tool as the model gets it
// ask <model> <requests> <log> [--adapter D] [--think] [--device cpu] [--minutes N] [--take N]
// score <requests> <log> [--wrong]         compares a log with the key
// play <examples> <training file> [--each]          plays scripted examples through the product's tools and writes the training rows
Console.OutputEncoding = System.Text.Encoding.UTF8;
var json = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
string here = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
string home = Environment.GetEnvironmentVariable("FUNCTION_MODEL_HOME") ?? (File.Exists(Path.Combine(here, "new-tools.json")) ? here : AppContext.BaseDirectory);
var newTools = (JsonArray)JsonNode.Parse(File.ReadAllText(Path.Combine(home, "new-tools.json")))!;
string? Option(string name) => Array.IndexOf(args, name) is >= 0 and int at ? args[at + 1] : null;
JsonNode[] Rows(string path) => [.. File.ReadLines(path).Where(l => l.Length > 0).Select(l => JsonNode.Parse(l)!)];

switch (args[0])
{
    case "tools":
        using (var stop = new CancellationTokenSource())
        {
            var any = new Bench(JsonNode.Parse("""{"cards":[],"mentions":[],"request":"x"}""")!, newTools, stop);
            Console.WriteLine(Definitions(any).ToJsonString(new JsonSerializerOptions(json) { WriteIndented = true }));
        }

        return 0;
    case "ask":
        return await AskAsync(args[1], args[2], args[3]);
    case "score":
        return Score.Run(Rows(args[1]), Rows(args[2]), newTools, args.Contains("--wrong"));
    case "play":
        return await PlayAsync(args[1], args[2]);
    default:
        return 1;
}

static JsonArray Definitions(Bench bench) => new([.. bench.Definitions.Select(d => (JsonNode)new JsonObject
{
    ["type"] = "function", ["function"] = new JsonObject { ["name"] = d.Name, ["description"] = d.Description, ["parameters"] = d.Parameters?.DeepClone() }
})]);

async Task<int> AskAsync(string path, string requests, string log)
{
    bool think = args.Contains("--think");
    var until = Stopwatch.StartNew();
    double minutes = double.Parse(Option("--minutes") ?? "8.3", System.Globalization.CultureInfo.InvariantCulture);
    HashSet<int> done = File.Exists(log) ? [.. Rows(log).Select(r => (int)r["id"]!)] : [];
    JsonNode[] rows = [.. Rows(requests).Where(r => !done.Contains((int)r["id"]!)).Take(int.Parse(Option("--take") ?? "9999", System.Globalization.CultureInfo.InvariantCulture))];
    if (rows.Length == 0)
    {
        return 0;
    }

    var load = Stopwatch.StartNew();
    // The product's own way to load a decoder; an adapter is merged into the weights while they are read.
    using PretrainedModel model = PretrainedModel.Load(path, IdrakModelHost.TextOptions(IdrakDevices.Named(Option("--device") ?? "cuda:0")) with { MergeAdapter = Option("--adapter") });
    int context = Math.Min(IdrakModelHost.ContextLength, model.MaxPositions);
    var chat = new ChatGenerator(model.CreateGenerator(), model.ChatTemplate ?? new ChatMLTemplate());
    Console.WriteLine($"loaded in {load.Elapsed.TotalSeconds:0.0} s; {string.Join(", ", model.Notes)}; placement {model.Placement?.ToString() ?? "all on the device"}");

    // As IdrakPadAgentService.ReplyOptions has them.
    GenerationOptions options = think
        ? new() { Temperature = 0.6f, TopK = 20, TopP = 0.95f, RepeatPenalty = 1f, Seed = 1, NumPredict = Math.Max(1536, context / 4), NumCtx = context, SlideContext = false, RepeatStop = 6 }
        : new() { Temperature = 0f, TopK = 1, TopP = 1f, RepeatPenalty = 1f, NumPredict = Math.Max(512, context / 4), NumCtx = context, SlideContext = false, RepeatStop = 6 };
    using var writer = new StreamWriter(log, append: true);
    foreach (JsonNode row in rows)
    {
        if (until.Elapsed.TotalMinutes > minutes)
        {
            Console.WriteLine("time is up; run again to go on");
            return 3;
        }

        using var stop = new CancellationTokenSource();
        var bench = new Bench(row, newTools, stop);
        JsonObject result = await bench.RunAsync(chat, think, options, stop.Token);
        await writer.WriteLineAsync(result.ToJsonString(json));
        await writer.FlushAsync();
    }

    Console.WriteLine($"{rows.Length} requests in {until.Elapsed.TotalSeconds:0} s; process {Process.GetCurrentProcess().PeakWorkingSet64 >> 20} MiB at most");
    return 0;
}

async Task<int> PlayAsync(string examples, string output)
{
    int rows = 0, bad = 0;
    using var writer = new StreamWriter(output);
    foreach (JsonNode row in Rows(examples))
    {
        using var stop = new CancellationTokenSource();
        JsonArray items = (JsonArray)row["items"]!;
        row["mentions"] = new JsonArray();
        var bench = new Bench(row, newTools, stop);
        var messages = new List<ChatMessage> { new("system", PadAgentTools.System) };
        string? problem = null;
        int last = 0;
        foreach (JsonNode? item in items)
        {
            bench.Next(item!);
            last = messages.Count;
            bench.Calls.Clear();
            ChatMessage[] script = [.. ((JsonArray)item!["script"]!).Select(s => s is JsonArray calls
                ? new ChatMessage("assistant", ToolCalls: [.. calls.Select(c => new ToolCall((string)c!["name"]!, bench.Keyed((JsonObject)c["args"]!)))])
                : new ChatMessage("assistant", (string)s!))];
            FakeChatModel model = FakeChatModel.Script(script);
            Conversation conversation = Conversation.For(model).Messages(messages).Tools(bench).MaxToolRounds(6).Think(false).Build();
            await conversation.SendAsync(await bench.PromptAsync());
            messages = conversation.Messages;
            problem ??= bench.Calls.Select(c => (string?)c["error"]).FirstOrDefault(e => e is not null && (bool?)item["refuse"] != true)
                ?? (script.SelectMany(s => s.ToolCalls ?? []).FirstOrDefault(c => bench.Definitions.All(d => d.Name != c.Name)) is { } hidden ? hidden.Name + " is not offered" : null)
                ?? (model.Requests.Count != script.Length ? "script not used up" : null);
            problem = problem is null || problem.Contains(" | ", StringComparison.Ordinal) ? problem : $"{problem} | {item["request"]}";
        }

        if (problem is not null)
        {
            bad++;
            Console.WriteLine($"BAD {row["id"]}: {problem}");
            continue;
        }

        // A reply without thinking starts with an empty thinking block. The template writes it for the last reply only, and for an
        // earlier one of the last request when it holds thinking: a line break is thinking that leaves the block empty.
        JsonObject[] written = [.. messages.Select(Message)];
        if (args.Contains("--each"))
        {
            // For rewards: one row for each reply of the first request, which is the row's last message.
            for (int i = last + 1; i < written.Length && items.Count == 1; i++)
            {
                if ((string?)written[i]["role"] == "assistant")
                {
                    await writer.WriteLineAsync(new JsonObject { ["messages"] = new JsonArray([.. written.Take(i + 1).Select(m => m.DeepClone())]), ["tools"] = Definitions(bench) }.ToJsonString(json));
                    rows++;
                }
            }

            continue;
        }

        foreach (JsonObject earlier in written[last..^1].Where(m => (string?)m["role"] == "assistant"))
        {
            earlier["reasoning_content"] = "\n";
        }

        await writer.WriteLineAsync(new JsonObject { ["messages"] = new JsonArray([.. written]), ["tools"] = Definitions(bench) }.ToJsonString(json));
        rows++;
    }

    Console.WriteLine($"{rows} training rows, {bad} bad examples left out");
    return bad == 0 ? 0 : 2;
}

static JsonObject Message(ChatMessage m)
{
    var message = new JsonObject { ["role"] = m.Role, ["content"] = m.Content };
    if (m.ToolName is not null)
    {
        message["name"] = m.ToolName;
    }

    if (m.ToolCalls is { Count: > 0 } calls)
    {
        message["tool_calls"] = new JsonArray([.. calls.Select(c => (JsonNode)new JsonObject { ["function"] = new JsonObject { ["name"] = c.Name, ["arguments"] = c.Arguments.DeepClone() } })]);
    }

    return message;
}
