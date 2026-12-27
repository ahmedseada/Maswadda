using System.Globalization;
using System.Text.Json.Nodes;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Elements;
using Maswadda.Application.LoadTests;
using Maswadda.Application.McpCards;
using Maswadda.Application.Ports;
using Maswadda.Application.RequestChains;

namespace Maswadda.Application.FillCard;

/// <summary>The fields of the cards that run something. They are only filled: whoever runs them asks as after any other change of their text.</summary>
public static partial class CardFills
{
    private const string Hidden = "(hidden)";

    // ---------------------------------------------------------------- requests

    private static JsonObject Request(ApiRequestData data)
    {
        JsonObject fields = Filled(("method", data.Method), ("address", data.Address));
        Add("query", data.Query);
        Add("headers", data.Headers);
        switch (data.BodyKind)
        {
            case ApiBodyKind.Form:
                Add("form", data.Form);
                break;
            case ApiBodyKind.Json or ApiBodyKind.Text when data.Body.Length > 0:
                fields["body"] = data.Body;
                break;
        }

        return fields;

        void Add(string name, IReadOnlyList<ApiRow> rows)
        {
            var pairs = new JsonObject();
            foreach (ApiRow row in rows.Where(r => r.On && r.Name.Length > 0))
            {
                pairs[row.Name] = row.Secret ? Hidden : row.Value;
            }

            if (pairs.Count > 0)
            {
                fields[name] = pairs;
            }
        }
    }

    private static (ApiRequestData Data, string? Note) Request(FillFields fields, ApiRequestData before)
    {
        string? method = fields.Text("method")?.ToUpperInvariant();
        if (method is { Length: > 0 } && !ApiRequestRules.Methods.Contains(method))
        {
            throw new FillFieldException($"“{method}” is not a method of this card.");
        }

        List<string> secrets = [];
        ApiRequestData data = before with
        {
            Method = string.IsNullOrEmpty(method) ? before.Method : method,
            Address = fields.Text("address") ?? before.Address,
            Query = Rows(fields.Pairs("query"), before.Query),
            Headers = Rows(fields.Pairs("headers"), before.Headers)
        };
        if (data.Address.Length == 0)
        {
            throw new FillFieldException("The answer has no address.");
        }

        IReadOnlyList<(string Name, string Value)>? form = fields.Node("form") is null ? null : fields.Pairs("form");
        JsonNode? body = fields.Node("body");
        string text = body switch { null => string.Empty, JsonObject or JsonArray => FillFields.Write(body), _ => fields.Text("body") ?? string.Empty };
        if (form is { Count: > 0 } && text.Length > 0)
        {
            throw new FillFieldException("The answer has a body and a form; a request has one of them.");
        }

        data = form is { Count: > 0 } ? data with { BodyKind = ApiBodyKind.Form, Form = Rows(form, before.Form) }
            : body is null && form is null ? data
            : text.Length == 0 ? data with { BodyKind = ApiBodyKind.None, Body = string.Empty }
            : data with { BodyKind = IsJson(text) ? ApiBodyKind.Json : ApiBodyKind.Text, Body = text };
        return (data, secrets.Count == 0 ? null : $"The value of {string.Join(", ", secrets.Distinct())} was not taken: type it on the card, where it is kept safe.");

        // A row keeps its id, so a value that is kept safe stays with it.
        IReadOnlyList<ApiRow> Rows(IReadOnlyList<(string Name, string Value)>? pairs, IReadOnlyList<ApiRow> rows)
        {
            if (pairs is null)
            {
                return rows;
            }

            secrets.AddRange(pairs.Where(p => ApiRequestRules.IsSecretName(p.Name) && p.Value.Length > 0 && p.Value != Hidden).Select(p => p.Name));
            return
            [
                .. pairs.Select(p => rows.FirstOrDefault(r => r.On && r.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase)) is { } same
                    ? same with { Name = p.Name, Value = p.Value } : new ApiRow { Name = p.Name, Value = p.Value }),
                .. rows.Where(r => !r.On)
            ];
        }
    }

    private static bool IsJson(string text)
    {
        try
        {
            return JsonNode.Parse(text) is JsonObject or JsonArray;
        }
        catch (System.Text.Json.JsonException)
        {
            return false;
        }
    }

    private static JsonObject Chain(string? stored)
    {
        var steps = new JsonArray();
        foreach (ChainStep step in RequestChainElementCore.Load(stored).Data.Steps)
        {
            JsonObject fields = Filled(("name", RequestChainElementCore.NameOf(step)));
            foreach ((string name, JsonNode? value) in step.Request is { } request ? Request(request) : [])
            {
                fields[name] = value?.DeepClone();
            }

            if (step.Status.Length > 0)
            {
                fields["expect"] = step.Status;
            }

            if (step.Keep.Count > 0)
            {
                fields["keep"] = new JsonObject(step.Keep.Select(k => KeyValuePair.Create(k.Name, (JsonNode?)ChainRules.ShortPath(k.Path))));
            }

            steps.Add(fields);
        }

        return new JsonObject { ["steps"] = steps };
    }

    private static FillResult Chain(string? stored, string answer, IDateTimeProvider clock)
    {
        FillFields fields = FillFields.Of(answer);
        IReadOnlyList<FillFields> steps = fields.Items("steps") ?? [];
        fields.End();
        if (steps.Count == 0)
        {
            return FillResult.DoesNotFit("There is no step in the answer.");
        }

        ChainData data = RequestChainElementCore.Load(stored).Data;
        if (data.Steps.Count + steps.Count > ChainRules.MaxSteps)
        {
            return FillResult.DoesNotFit($"A chain has {ChainRules.MaxSteps} steps at most.");
        }

        List<ChainStep> next = [.. data.Steps];
        List<string> notes = [];
        foreach (FillFields step in steps)
        {
            (ApiRequestData request, string? note) = Request(step, new ApiRequestData());
            IReadOnlyList<(string Name, string Value)> keep = step.Pairs("keep") ?? [];
            if (keep.FirstOrDefault(k => !Variables.VariableSyntax.IsName(k.Name)).Name is { } bad)
            {
                return FillResult.DoesNotFit($"“{bad}” cannot be the name of a kept value.");
            }

            next.Add(new ChainStep
            {
                Name = step.Text("name") ?? string.Empty,
                Request = request,
                Status = step.Text("expect") ?? string.Empty,
                Keep = [.. keep.Select(k => new ChainKeep { Name = k.Name, Path = k.Value })]
            });
            step.End();
            if (note is not null)
            {
                notes.Add(note);
            }
        }

        return FillResult.Fits(new RequestChainElementCore(data with { Steps = next }).Save(), notes.Count == 0 ? null : string.Join(' ', notes.Distinct()));
    }

    // ---------------------------------------------------------------- terminals and servers

    private static JsonObject Terminal(string? stored)
    {
        TerminalElementData data = TerminalElementCore.Load(stored).Data;
        return Filled(("shell", data.Shell), ("folder", data.Folder));
    }

    private static FillResult Terminal(string? stored, string answer, IDateTimeProvider clock)
    {
        FillFields fields = FillFields.Of(answer);
        TerminalElementCore core = TerminalElementCore.Load(stored);
        if (fields.Text("shell") is { Length: > 0 } shell)
        {
            core.Data.Shell = TerminalElementCore.Shells.FirstOrDefault(s => s.Equals(shell, StringComparison.OrdinalIgnoreCase)) ?? throw new FillFieldException($"“{shell}” is not a shell of this card.");
        }

        core.Data.Folder = Folder(fields) ?? core.Data.Folder;
        fields.End();
        return FillResult.Fits(core.Save());
    }

    private static string? Folder(FillFields fields) => fields.Text("folder") is not { Length: > 0 } folder ? null
        : TerminalElementCore.IsFolder(folder) ? folder : throw new FillFieldException($"“{folder}” is not the full path of a folder.");

    private static JsonObject Server(string? stored)
    {
        TestServerElementCore core = TestServerElementCore.Load(stored);
        JsonObject fields = Filled(("name", core.Name), ("folder", core.Data.Folder));
        fields["https"] = core.Data.Https;
        return fields;
    }

    private static FillResult Server(string? stored, string answer, IDateTimeProvider clock)
    {
        FillFields fields = FillFields.Of(answer);
        TestServerElementCore core = TestServerElementCore.Load(stored);
        string? name = fields.Text("name");
        if (name is { Length: > 0 } && !TestServerElementCore.IsName(name))
        {
            return FillResult.DoesNotFit($"“{name}” cannot be the name: it has small letters, digits and - only.");
        }

        TestServerElementData data = core.Data;
        core.Set(data with { Name = string.IsNullOrEmpty(name) ? data.Name : name, Folder = Folder(fields) ?? data.Folder, Https = fields.YesNo("https") ?? data.Https });
        fields.End();
        return FillResult.Fits(core.Save());
    }

    private static JsonObject Load(string? stored)
    {
        LoadTestElementData data = LoadTestElementCore.Load(stored).Data;
        JsonObject fields = Filled(("mode", data.Mode.ToString().ToLowerInvariant()), ("address", data.Target.Address));
        fields["requests"] = data.Requests;
        fields["atOnce"] = data.AtOnce;
        if (data.Mode == LoadMode.Stress)
        {
            fields["upTo"] = data.UpTo;
        }

        fields["seconds"] = data.Seconds;
        return fields;
    }

    private static FillResult Load(string? stored, string answer, IDateTimeProvider clock)
    {
        FillFields fields = FillFields.Of(answer);
        LoadTestElementCore core = LoadTestElementCore.Load(stored);
        LoadTestElementData data = core.Data;
        string? address = fields.Text("address");
        core.Set(data with
        {
            Mode = fields.Choice<LoadMode>("mode") ?? data.Mode,
            Target = string.IsNullOrEmpty(address) ? data.Target : new LoadTargetData { Address = address },
            Requests = fields.Whole("requests", 1, LoadPlan.MaxRequests) ?? data.Requests,
            AtOnce = fields.Whole("atOnce", 1, LoadPlan.MaxAtOnce) ?? data.AtOnce,
            UpTo = fields.Whole("upTo", 2, LoadPlan.MaxAtOnce) ?? data.UpTo,
            Seconds = fields.Whole("seconds", 1, LoadPlan.MaxSeconds) ?? data.Seconds
        });
        fields.End();
        return FillResult.Fits(core.Save());
    }

    // ---------------------------------------------------------------- events and hooks

    private static JsonObject Hook(string? stored)
    {
        HookElementData data = HookElementCore.Load(stored).Data;
        JsonObject fields = Filled(("action", data.Action.ToString()), ("check", data.Check.ToString()), ("checkText", data.CheckText));
        if (data.Check == HookCheck.Wait)
        {
            fields["waitMinutes"] = data.WaitMinutes;
        }

        if (data.Action == HookAction.Colour)
        {
            fields["colour"] = data.Colour;
        }

        return fields;
    }

    private static FillResult Hook(string? stored, string answer, IDateTimeProvider clock)
    {
        FillFields fields = FillFields.Of(answer);
        HookElementCore core = HookElementCore.Load(stored);
        HookElementData data = core.Data;
        HookElementData next = data with
        {
            Action = fields.Choice<HookAction>("action") ?? data.Action,
            Check = fields.Choice<HookCheck>("check") ?? data.Check,
            CheckText = fields.Text("checkText") ?? data.CheckText,
            WaitMinutes = fields.Whole("waitMinutes", 1, 24 * 60) ?? data.WaitMinutes,
            Colour = fields.Text("colour") is { Length: > 0 } colour ? ColorValue.TryParse(colour, out _) ? colour : throw new FillFieldException($"“{colour}” is not a colour.") : data.Colour
        };
        fields.End();
        if (next.Action == HookAction.None)
        {
            return FillResult.DoesNotFit("The answer does not say what the hook does.");
        }

        if (next.Check is HookCheck.Contains or HookCheck.Ask && next.CheckText.Length == 0)
        {
            return FillResult.DoesNotFit("The answer does not say what the hook looks for.");
        }

        core.Set(next);
        return FillResult.Fits(core.Save());
    }

    private static JsonObject Event(string? stored)
    {
        EventElementData data = EventElementCore.Load(stored).Data;
        JsonObject fields = Filled(("kind", data.Kind.ToString()));
        if (data.Kind == EventKind.AtTime)
        {
            fields["at"] = data.At.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        else if (data.Kind == EventKind.Every)
        {
            fields["minutes"] = data.Minutes;
        }

        foreach ((string name, JsonNode? value) in Filled(("folder", data.Folder), ("filter", data.Filter), ("repository", data.Repository)))
        {
            fields[name] = value?.DeepClone();
        }

        return fields;
    }

    private static FillResult Event(string? stored, string answer, IDateTimeProvider clock)
    {
        FillFields fields = FillFields.Of(answer);
        EventElementCore core = EventElementCore.Load(stored);
        EventElementData data = core.Data;
        TimeOnly at = data.At;
        if (fields.Text("at") is { Length: > 0 } time && !TimeOnly.TryParseExact(time, ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out at))
        {
            return FillResult.DoesNotFit($"“{time}” is not a time such as 09:00.");
        }

        string? repository = fields.Text("repository");
        EventElementData next = data with
        {
            Kind = fields.Choice<EventKind>("kind") ?? data.Kind,
            At = at,
            Minutes = fields.Whole("minutes", 1, EventElementCore.MaxMinutes) ?? data.Minutes,
            Folder = Folder(fields) ?? data.Folder,
            Filter = fields.Text("filter") ?? data.Filter,
            Repository = string.IsNullOrEmpty(repository) ? data.Repository : repository
        };
        fields.End();
        if (next.Kind == EventKind.None)
        {
            return FillResult.DoesNotFit("The answer does not say which event it is.");
        }

        core.Set(next);
        return !string.IsNullOrEmpty(repository) && core.Data.Repository.Length == 0 ? FillResult.DoesNotFit($"“{repository}” is not the address of a repository.") : FillResult.Fits(core.Save());
    }

    // ---------------------------------------------------------------- the fields of a tool

    private static string Describe(McpField field) =>
        $"\"{(field.Name.Length == 0 ? McpToolForm.Input : field.Name)}\": {field.Kind switch { McpFieldKind.Number => "a number", McpFieldKind.YesNo => "true or false", McpFieldKind.Choice => $"one of {string.Join(", ", field.Options)}", McpFieldKind.Json => "JSON", _ => "a text" }}"
        + (field.IsRequired ? ", required" : string.Empty)
        + (field.Description.Length == 0 ? string.Empty : $". {field.Description.ReplaceLineEndings(" ")}");

    private static JsonObject Tool(string? stored)
    {
        McpToolData data = McpToolElementCore.Load(stored).Data;
        return Filled([.. McpToolForm.Read(data.Schema).Select(f => (f.Name.Length == 0 ? McpToolForm.Input : f.Name, (string?)data.Values.GetValueOrDefault(f.Name)))]);
    }

    private static FillResult Tool(string? stored, string answer, IDateTimeProvider clock)
    {
        FillFields fields = FillFields.Of(answer);
        McpToolElementCore core = McpToolElementCore.Load(stored);
        foreach (McpField field in McpToolForm.Read(core.Data.Schema))
        {
            string name = field.Name.Length == 0 ? McpToolForm.Input : field.Name;
            if (fields.Node(name) is not { } node)
            {
                continue;
            }

            core.SetValue(field.Name, field.Kind switch
            {
                McpFieldKind.Number => fields.Number(name, decimal.MinValue, decimal.MaxValue)?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                McpFieldKind.YesNo => fields.YesNo(name) is { } yes ? yes ? "true" : "false" : string.Empty,
                McpFieldKind.Choice when fields.Text(name) is { Length: > 0 } chosen => field.Options.Contains(chosen) ? chosen : throw new FillFieldException($"“{chosen}” is not a choice of “{name}”."),
                McpFieldKind.Json => node is JsonObject or JsonArray ? FillFields.Write(node) : fields.Text(name) ?? string.Empty,
                _ => fields.Text(name) ?? string.Empty
            });
        }

        fields.End();
        return FillResult.Fits(core.Save());
    }
}
