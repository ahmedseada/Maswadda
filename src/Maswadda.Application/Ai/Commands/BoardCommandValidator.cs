using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ai.Commands;

/// <summary>Result of validating a JSON command plan against <see cref="BoardCommandCatalog"/>.</summary>
public sealed record BoardCommandValidation(
    IReadOnlyList<BoardCommandStep> Steps,
    string? Clarification,
    IReadOnlyList<string> Errors,
    bool IsUnsafe)
{
    public bool IsValid => Errors.Count == 0 && Clarification is null && Steps.Count > 0;
}

/// <summary>
/// The single gate every plan passes, whether it came from the grammar or the model: JSON shape, allowed actions only,
/// typed and range-checked arguments, and a valid target. Destructive or unknown actions are rejected.
/// </summary>
/// <remarks>
/// Plan JSON: <c>{"steps":[{"action":"card.move","target":{"scope":"all","type":"code","filter":"tasks",
/// "titleContains":"risk"},"args":{"direction":"right","distance":240}}]}</c>, or <c>{"clarify":"question"}</c>.
/// </remarks>
public static partial class BoardCommandValidator
{
    private static readonly JsonDocumentOptions LenientOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>Parses model output leniently (think blocks, code fences, prose around the JSON) and validates it.</summary>
    public static BoardCommandValidation ValidateJson(string? raw)
    {
        JsonNode? root = TryParseLenient(raw);
        return root is null
            ? new BoardCommandValidation([], null, ["The reply was not a JSON command plan."], IsUnsafe: false)
            : Validate(root);
    }

    /// <summary>Validates a parsed plan.</summary>
    public static BoardCommandValidation Validate(JsonNode root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root is not JsonObject obj)
        {
            return Fail("A command plan must be a JSON object.");
        }

        string? clarify = ReadString(obj, "clarify") ?? ReadString(obj, "question");
        JsonArray? steps = obj["steps"] as JsonArray;
        if (steps is null && obj["action"] is not null)
        {
            steps = [obj.DeepClone()];
        }

        if (steps is null || steps.Count == 0)
        {
            return clarify is not null
                ? new BoardCommandValidation([], clarify.Trim(), [], IsUnsafe: false)
                : Fail("The plan has no steps.");
        }

        if (steps.Count > BoardCommandCatalog.MaxSteps)
        {
            return Fail($"A plan can have at most {BoardCommandCatalog.MaxSteps} steps.");
        }

        List<BoardCommandStep> validated = [];
        List<string> errors = [];
        bool unsafeAction = false;
        foreach (JsonNode? stepNode in steps)
        {
            if (stepNode is not JsonObject stepObj)
            {
                errors.Add("Each step must be a JSON object.");
                continue;
            }

            string? action = ReadString(stepObj, "action")?.Trim();
            if (string.IsNullOrWhiteSpace(action))
            {
                errors.Add("A step has no action.");
                continue;
            }

            BoardCommandActionSpec? spec = BoardCommandCatalog.Find(action);
            if (spec is null)
            {
                if (BoardCommandCatalog.IsForbiddenAction(action))
                {
                    unsafeAction = true;
                    errors.Add($"“{action}” is not allowed: Ask Maswadda never deletes, runs programs, or changes settings.");
                }
                else
                {
                    errors.Add($"“{action}” is not an action Ask Maswadda knows.");
                }

                continue;
            }

            BoardCommandTarget? target = null;
            if (spec.NeedsTarget)
            {
                target = ParseTarget(stepObj["target"], errors);
                if (target is null)
                {
                    continue;
                }
            }

            BoardCommandArgs? args = ParseArgs(spec, stepObj["args"] as JsonObject, errors);
            if (args is not null)
            {
                validated.Add(new BoardCommandStep(spec.Id, target, args));
            }
        }

        return new BoardCommandValidation(errors.Count == 0 ? validated : [], null, errors, unsafeAction);
    }

    /// <summary>Extracts and parses the JSON object in model output; null when there is none.</summary>
    public static JsonNode? TryParseLenient(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string text = ThinkBlockRegex().Replace(raw, string.Empty);
        text = text.Replace("```json", string.Empty, StringComparison.OrdinalIgnoreCase).Replace("```", string.Empty);
        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        string candidate = text[start..(end + 1)];
        JsonNode? parsed = TryParse(candidate);
        if (parsed is null && !candidate.Contains('"') && candidate.Contains('\''))
        {
            parsed = TryParse(candidate.Replace('\'', '"'));
        }

        return parsed;
    }

    private static JsonNode? TryParse(string json)
    {
        try
        {
            return JsonNode.Parse(json, documentOptions: LenientOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static BoardCommandTarget? ParseTarget(JsonNode? node, List<string> errors)
    {
        if (node is null)
        {
            errors.Add("Which cards? The step has no target.");
            return null;
        }

        if (node is JsonValue)
        {
            string? word = ReadScalar(node);
            return ParseTargetWord(word, errors);
        }

        if (node is not JsonObject obj)
        {
            errors.Add("The target must be an object.");
            return null;
        }

        string? scopeText = ReadString(obj, "scope")?.Trim().ToLowerInvariant();
        BoardCommandScope scope;
        switch (scopeText)
        {
            case null or "" or "selected" or "selection" or "these" or "this" or "current":
                scope = BoardCommandScope.Selected;
                break;
            case "all" or "every" or "everything" or "board" or "pad":
                scope = BoardCommandScope.All;
                break;
            default:
                errors.Add($"Unknown target scope “{scopeText}” (use selected or all).");
                return null;
        }

        CanvasItemType? type = null;
        string? typeText = ReadString(obj, "type");
        if (!string.IsNullOrWhiteSpace(typeText) && !IsAnyWord(typeText))
        {
            type = BoardCommandCatalog.ParseItemType(typeText);
            if (type is null)
            {
                errors.Add($"Unknown card type “{typeText}”.");
                return null;
            }
        }

        BoardCommandTaskFilter filter = BoardCommandTaskFilter.None;
        string? filterText = ReadString(obj, "filter")?.Trim().ToLowerInvariant().Replace(" ", "_").Replace("-", "_");
        if (!string.IsNullOrWhiteSpace(filterText) && filterText != "none")
        {
            filter = filterText switch
            {
                "tasks" or "task" => BoardCommandTaskFilter.Tasks,
                "open_tasks" or "open" or "todo" or "not_done" or "undone" => BoardCommandTaskFilter.OpenTasks,
                "done_tasks" or "done" or "completed" or "finished" => BoardCommandTaskFilter.DoneTasks,
                "not_tasks" or "non_tasks" => BoardCommandTaskFilter.NotTasks,
                _ => (BoardCommandTaskFilter)(-1)
            };
            if ((int)filter < 0)
            {
                errors.Add($"Unknown target filter “{filterText}”.");
                return null;
            }
        }

        string? contains = ReadString(obj, "titleContains") ?? ReadString(obj, "title_contains") ?? ReadString(obj, "title");
        if (contains is not null && contains.Trim().Length > 80)
        {
            errors.Add("The title filter is too long.");
            return null;
        }

        return new BoardCommandTarget(scope, type, filter, string.IsNullOrWhiteSpace(contains) ? null : contains.Trim());
    }

    private static BoardCommandTarget? ParseTargetWord(string? word, List<string> errors)
    {
        string w = (word ?? string.Empty).Trim().ToLowerInvariant();
        switch (w)
        {
            case "selected" or "selection" or "these" or "this":
                return BoardCommandTarget.Selection;
            case "all" or "everything":
                return new BoardCommandTarget(BoardCommandScope.All);
            case "tasks":
                return new BoardCommandTarget(BoardCommandScope.All, TaskFilter: BoardCommandTaskFilter.Tasks);
        }

        CanvasItemType? type = BoardCommandCatalog.ParseItemType(w);
        if (type is not null)
        {
            return new BoardCommandTarget(BoardCommandScope.All, type);
        }

        errors.Add($"Unknown target “{word}”.");
        return null;
    }

    private static BoardCommandArgs? ParseArgs(BoardCommandActionSpec spec, JsonObject? argsObj, List<string> errors)
    {
        BoardCommandArgs args = BoardCommandArgs.Empty;
        int errorsBefore = errors.Count;
        foreach (BoardCommandArgSpec arg in spec.Args)
        {
            JsonNode? node = argsObj?[arg.Name];
            if (node is null || (node is JsonValue && string.IsNullOrWhiteSpace(ReadScalar(node))))
            {
                if (arg.Required)
                {
                    errors.Add($"{spec.Label}: “{arg.Name}” is required ({arg.Description}).");
                }
                else if (arg.Default is not null)
                {
                    args = args.With(arg.Name, arg.Default);
                }

                continue;
            }

            switch (arg.Kind)
            {
                case BoardCommandArgKind.Choice:
                {
                    string value = (ReadScalar(node) ?? string.Empty).Trim().ToLowerInvariant();
                    if (arg.Choices is null || !arg.Choices.Contains(value))
                    {
                        errors.Add($"{spec.Label}: “{value}” is not a valid {arg.Name} ({arg.Description}).");
                    }
                    else
                    {
                        args = args.With(arg.Name, value);
                    }

                    break;
                }

                case BoardCommandArgKind.Integer:
                {
                    string text = ReadScalar(node) ?? string.Empty;
                    if (!double.TryParse(text.Trim().TrimEnd('x', 'p', 'X', 'P'), NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                        || number < arg.Min || number > arg.Max)
                    {
                        errors.Add($"{spec.Label}: {arg.Name} must be a number from {arg.Min} to {arg.Max}.");
                    }
                    else
                    {
                        args = args.With(arg.Name, BoardCommandCatalog.Invariant((int)Math.Round(number)));
                    }

                    break;
                }

                case BoardCommandArgKind.Text:
                {
                    string value = (ReadScalar(node) ?? string.Empty).Trim();
                    if (value.Length > arg.MaxLength)
                    {
                        errors.Add($"{spec.Label}: {arg.Name} is too long (at most {arg.MaxLength} characters).");
                    }
                    else if (value.Length > 0)
                    {
                        args = args.With(arg.Name, value);
                    }

                    break;
                }

                case BoardCommandArgKind.Color:
                {
                    string? color = BoardCommandColors.Normalize(ReadScalar(node));
                    if (color is null)
                    {
                        errors.Add($"{spec.Label}: “{ReadScalar(node)}” is not a colour I know (try red, blue, green… or #RRGGBB).");
                    }
                    else
                    {
                        args = args.With(arg.Name, color);
                    }

                    break;
                }

                case BoardCommandArgKind.NameList:
                {
                    List<string> names = node is JsonArray array
                        ? array.Select(ReadScalar).Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList()
                        : (ReadScalar(node) ?? string.Empty).Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    if (names.Count > 50 || names.Any(n => n.Length > 120))
                    {
                        errors.Add($"{spec.Label}: too many or too long {arg.Name}.");
                    }
                    else if (names.Count > 0)
                    {
                        args = args.WithList(arg.Name, names);
                    }

                    break;
                }
            }
        }

        return errors.Count == errorsBefore ? args : null;
    }

    private static bool IsAnyWord(string text) =>
        text.Trim().ToLowerInvariant() is "any" or "all" or "card" or "cards" or "*";

    private static string? ReadString(JsonObject obj, string name) =>
        obj.TryGetPropertyValue(name, out JsonNode? node) ? ReadScalar(node) : null;

    private static string? ReadScalar(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number => value.ToJsonString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static BoardCommandValidation Fail(string error) => new([], null, [error], IsUnsafe: false);

    [GeneratedRegex(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex ThinkBlockRegex();
}
