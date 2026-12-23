using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ai.Commands;

/// <summary>What the built-in grammar made of a request.</summary>
public enum BoardCommandGrammarStatus
{
    /// <summary>Not a phrasing the grammar knows; the model (if available) gets a try.</summary>
    NoMatch = 0,

    /// <summary>Parsed into a plan (still validated like any other plan).</summary>
    Matched = 1,

    /// <summary>Recognised but ambiguous ("these pads"): ask instead of guessing.</summary>
    NeedsClarification = 2,

    /// <summary>A destructive request: refused outright.</summary>
    Refused = 3
}

/// <summary>Grammar result: a JSON plan (same schema the model emits) or a message.</summary>
public sealed record BoardCommandGrammarResult(BoardCommandGrammarStatus Status, JsonObject? Plan = null, string? Message = null);

/// <summary>
/// Deterministic fallback for common phrasings, so Ask Maswadda works with no model at all. It emits the same plan JSON
/// as the model, and the plan then goes through <see cref="BoardCommandValidator"/> like any other.
/// Clauses can be chained with "then", ";" or "and" + a new verb; "them" / "it" refer to the previous clause's cards.
/// </summary>
public static partial class BoardCommandGrammar
{
    public const string RefusalMessage =
        "Ask Maswadda never deletes anything. Select the cards and press Delete, so you see exactly what goes.";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    private const string Verbs =
        "move|shift|push|slide|colou?r|paint|make|set|turn|fold|collapse|unfold|expand|mark|complete|finish|check|tick|uncheck|reopen|link|connect|join|chain|arrange|lay|layout|organi[sz]e|put|place|line|align|stack|create|add|new|convert|build|generate|reset";

    public static BoardCommandGrammarResult Parse(string? request)
    {
        string text = Normalize(request);
        if (text.Length == 0)
        {
            return new BoardCommandGrammarResult(BoardCommandGrammarStatus.NoMatch);
        }

        if (RefusalRegex().IsMatch(text) && !ColorResetRegex().IsMatch(text))
        {
            return new BoardCommandGrammarResult(BoardCommandGrammarStatus.Refused, Message: RefusalMessage);
        }

        var steps = new JsonArray();
        JsonObject? previousTarget = null;
        foreach (string clause in SplitClauses(text))
        {
            ClauseResult result = ParseClause(clause, previousTarget);
            switch (result.Status)
            {
                case BoardCommandGrammarStatus.Matched:
                    steps.Add(result.Step);
                    previousTarget = result.Step!["target"] as JsonObject ?? previousTarget;
                    break;
                case BoardCommandGrammarStatus.NeedsClarification:
                case BoardCommandGrammarStatus.Refused:
                    return new BoardCommandGrammarResult(result.Status, Message: result.Message);
                default:
                    return new BoardCommandGrammarResult(BoardCommandGrammarStatus.NoMatch);
            }
        }

        return steps.Count == 0
            ? new BoardCommandGrammarResult(BoardCommandGrammarStatus.NoMatch)
            : new BoardCommandGrammarResult(BoardCommandGrammarStatus.Matched, new JsonObject { ["steps"] = steps });
    }

    private sealed record ClauseResult(BoardCommandGrammarStatus Status, JsonObject? Step = null, string? Message = null)
    {
        public static ClauseResult NoMatch { get; } = new(BoardCommandGrammarStatus.NoMatch);
    }

    private static ClauseResult ParseClause(string clause, JsonObject? previousTarget)
    {
        Match m;

        // Folder and card creation first: "make a folder…" / "make a task list…" must not read as "make X red".
        if ((m = CreateFolderRegex().Match(clause)).Success)
        {
            return CreateFolder(m);
        }

        if ((m = ToTaskListFromRegex().Match(clause)).Success || (m = ToTaskListIntoRegex().Match(clause)).Success)
        {
            JsonObject? target = ParseTarget(m.Groups["target"].Value, previousTarget, defaultSelected: true);
            if (target is null)
            {
                return ClauseResult.NoMatch;
            }

            var args = new JsonObject();
            if (m.Groups["title"].Success)
            {
                args["title"] = StripQuotes(m.Groups["title"].Value);
            }

            return Step(BoardCommandCatalog.ToTaskList, target, args);
        }

        if ((m = CreateCardRegex().Match(clause)).Success)
        {
            string type = Lower(m.Groups["type"]) switch
            {
                var t when t.Contains("task") || t.Contains("check") || t.Contains("do") => "tasklist",
                var t when t.Contains("code") || t.Contains("snippet") => "code",
                var t when t.Contains("list") => "bullets",
                _ => "note"
            };
            var args = new JsonObject { ["type"] = type, ["title"] = StripQuotes(m.Groups["title"].Value) };
            if (m.Groups["text"].Success)
            {
                string body = m.Groups["text"].Value.Trim();
                args["text"] = type is "tasklist" or "bullets"
                    ? string.Join('\n', SplitNames(body))
                    : body;
            }

            return new ClauseResult(BoardCommandGrammarStatus.Matched, new JsonObject { ["action"] = BoardCommandCatalog.Create, ["args"] = args });
        }

        if ((m = ColorResetRegex().Match(clause)).Success)
        {
            JsonObject? target = ParseTarget(m.Groups["target"].Value, previousTarget, defaultSelected: false);
            return target is null
                ? ClauseResult.NoMatch
                : Step(BoardCommandCatalog.Color, target, new JsonObject { ["color"] = BoardCommandColors.None, ["part"] = PartOf(m) });
        }

        if ((m = ColorOfRegex().Match(clause)).Success || (m = ColorRegex().Match(clause)).Success)
        {
            // "make all images tasks" also fits the colour pattern; only a real colour word makes it a colour step.
            string? color = BoardCommandColors.Normalize(m.Groups["color"].Value);
            JsonObject? target = color is null ? null : ParseTarget(m.Groups["target"].Value, previousTarget, defaultSelected: false);
            if (color is not null && target is not null)
            {
                return Step(BoardCommandCatalog.Color, target, new JsonObject { ["color"] = color, ["part"] = PartOf(m) });
            }
        }

        if ((m = MoveDistanceFirstRegex().Match(clause)).Success || (m = MoveRegex().Match(clause)).Success)
        {
            JsonObject? target = ParseTarget(m.Groups["target"].Value, previousTarget, defaultSelected: false);
            if (target is null)
            {
                return ClauseResult.NoMatch;
            }

            var args = new JsonObject { ["direction"] = Lower(m.Groups["dir"]) };
            if (m.Groups["n"].Success)
            {
                args["distance"] = int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);
            }

            return Step(BoardCommandCatalog.Move, target, args);
        }

        if ((m = FoldRegex().Match(clause)).Success)
        {
            JsonObject? target = ParseTarget(m.Groups["target"].Value, previousTarget, defaultSelected: false);
            string state = Lower(m.Groups["verb"]) is "unfold" or "expand" or "open up" ? "unfold" : "fold";
            return target is null ? ClauseResult.NoMatch : Step(BoardCommandCatalog.Fold, target, new JsonObject { ["state"] = state });
        }

        if ((m = MarkAsRegex().Match(clause)).Success)
        {
            JsonObject? target = ParseTarget(m.Groups["target"].Value, previousTarget, defaultSelected: false);
            string state = WhitespaceRegex().Replace(Lower(m.Groups["state"]), " ") switch
            {
                "done" or "complete" or "completed" or "finished" or "checked" => "done",
                "open" or "not done" or "undone" or "incomplete" or "unchecked" or "todo" or "to do" or "to-do" => "open",
                var s when s.StartsWith("not", StringComparison.Ordinal) || s.StartsWith("no ", StringComparison.Ordinal) => "none",
                _ => "task"
            };
            return target is null ? ClauseResult.NoMatch : Step(BoardCommandCatalog.Task, target, new JsonObject { ["state"] = state });
        }

        if ((m = TaskVerbRegex().Match(clause)).Success)
        {
            JsonObject? target = ParseTarget(m.Groups["target"].Value, previousTarget, defaultSelected: false);
            string state = Lower(m.Groups["verb"]) is "uncheck" or "reopen" ? "open" : "done";
            return target is null ? ClauseResult.NoMatch : Step(BoardCommandCatalog.Task, target, new JsonObject { ["state"] = state });
        }

        if ((m = MakeTasksRegex().Match(clause)).Success)
        {
            JsonObject? target = ParseTarget(m.Groups["target"].Value, previousTarget, defaultSelected: false);
            return target is null ? ClauseResult.NoMatch : Step(BoardCommandCatalog.Task, target, new JsonObject { ["state"] = "task" });
        }

        if ((m = ArrangeRegex().Match(clause)).Success)
        {
            JsonObject? target = ParseTarget(m.Groups["target"].Value, previousTarget, defaultSelected: false);
            string layout = Lower(m.Groups["layout"]) switch
            {
                "grid" => "grid",
                var l when l.StartsWith("vertical", StringComparison.Ordinal) || l == "column" || l == "stack" => "column",
                _ => "row"
            };
            return target is null ? ClauseResult.NoMatch : Step(BoardCommandCatalog.Arrange, target, new JsonObject { ["layout"] = layout });
        }

        if ((m = ConnectRegex().Match(clause)).Success)
        {
            JsonObject? target = ParseTarget(m.Groups["target"].Value, previousTarget, defaultSelected: false);
            string modeText = Lower(m.Groups["mode"]);
            string mode = m.Groups["mode"].Success && (modeText.Contains("first") || modeText.Contains("hub") || modeText.Contains("star"))
                ? "hub"
                : "chain";
            return target is null ? ClauseResult.NoMatch : Step(BoardCommandCatalog.Connect, target, new JsonObject { ["mode"] = mode });
        }

        return ClauseResult.NoMatch;
    }

    private static ClauseResult CreateFolder(Match m)
    {
        string name = StripQuotes(m.Groups["name"].Value);
        if (name.Length == 0)
        {
            return new ClauseResult(BoardCommandGrammarStatus.NeedsClarification, Message: "What should the folder be called?");
        }

        var args = new JsonObject { ["name"] = name };
        if (m.Groups["pads"].Success)
        {
            string pads = m.Groups["pads"].Value.Trim();
            if (TheseOrSelectedPadsRegex().IsMatch(pads))
            {
                return new ClauseResult(
                    BoardCommandGrammarStatus.NeedsClarification,
                    Message: $"Which pads should go into “{name}”? Name them (for example “…with pads Physics and Notes”) or say “with this pad”.");
            }

            if (ThisPadRegex().IsMatch(pads))
            {
                args["pads"] = new JsonArray("current");
            }
            else
            {
                string list = PadsPrefixRegex().Replace(pads, string.Empty);
                var names = new JsonArray();
                foreach (string padName in SplitNames(list))
                {
                    names.Add(padName);
                }

                if (names.Count == 0)
                {
                    return ClauseResult.NoMatch;
                }

                args["pads"] = names;
            }
        }

        return new ClauseResult(BoardCommandGrammarStatus.Matched, new JsonObject { ["action"] = BoardCommandCatalog.CreateFolder, ["args"] = args });
    }

    /// <summary>Parses a target phrase ("all code cards", "the selected notes", "open tasks", "them").</summary>
    private static JsonObject? ParseTarget(string phrase, JsonObject? previousTarget, bool defaultSelected)
    {
        Match titled = TitledRegex().Match(phrase.Trim());
        if (titled.Success)
        {
            var titledTarget = new JsonObject
            {
                ["scope"] = titled.Groups["sel"].Success ? "selected" : "all",
                ["titleContains"] = StripQuotes(titled.Groups["text"].Value)
            };
            if (titled.Groups["type"].Success && BoardCommandCatalog.ParseItemType(titled.Groups["type"].Value) is { } titledType)
            {
                titledTarget["type"] = titledType.ToString();
            }

            return titledTarget;
        }

        string p = phrase.Trim().ToLowerInvariant();
        if (p is "them" or "it" or "those" or "these ones" && previousTarget is not null)
        {
            return (JsonObject)previousTarget.DeepClone();
        }

        bool all = false;
        bool selected = false;
        bool stripped = true;
        while (stripped)
        {
            stripped = false;
            Match prefix = AllPrefixRegex().Match(p);
            if (prefix.Success)
            {
                all = true;
            }
            else if ((prefix = SelectedPrefixRegex().Match(p)).Success)
            {
                selected = true;
            }
            else
            {
                prefix = ArticleRegex().Match(p);
            }

            if (prefix.Success && prefix.Length > 0)
            {
                p = p[prefix.Length..].Trim();
                stripped = true;
            }
        }

        p = CardsSuffixRegex().Replace(p, string.Empty).Trim();
        var target = new JsonObject();

        // "the selected cards", "these", "this note", "everything", "all cards".
        if (p.Length == 0 || IsGenericNoun(p) || (selected && p is "note" or "notes") || p is "it" or "them" or "selection" or "everything" or "all")
        {
            if (p is "everything" or "all" || (all && !selected))
            {
                target["scope"] = "all";
                return target;
            }

            if (selected || p is "it" or "them" or "selection" || (defaultSelected && p.Length > 0))
            {
                target["scope"] = "selected";
                return target;
            }

            // A bare "cards" is ambiguous (all? the selected ones?): leave it to the model or a clarifying question.
            return null;
        }

        Match task = TaskWordRegex().Match(p);
        if (task.Success)
        {
            target["scope"] = selected ? "selected" : "all";
            target["filter"] = task.Groups["kind"].Value switch
            {
                "open" or "unfinished" or "pending" or "remaining" or "incomplete" => "open_tasks",
                "done" or "completed" or "finished" => "done_tasks",
                _ => "tasks"
            };
            return target;
        }

        CanvasItemType? type = BoardCommandCatalog.ParseItemType(p);
        if (type is null)
        {
            return null;
        }

        // "create a task list from the note" means the selected note; "fold the code cards" means all of them.
        bool singular = !p.EndsWith('s');
        target["scope"] = selected || (defaultSelected && singular && !all) ? "selected" : "all";
        target["type"] = type.Value.ToString();
        return target;
    }

    private static bool IsGenericNoun(string word) =>
        word is "card" or "cards" or "item" or "items" or "one" or "ones" or "element" or "elements";

    private static ClauseResult Step(string action, JsonObject target, JsonObject args) =>
        new(BoardCommandGrammarStatus.Matched, new JsonObject { ["action"] = action, ["target"] = target, ["args"] = args });

    private static string PartOf(Match m) => m.Groups["part"].Success ? Lower(m.Groups["part"]) switch
    {
        "outline" or "edge" => "border",
        "font" or "text" => "text",
        var part => part
    } : "background";

    private static IEnumerable<string> SplitClauses(string text)
    {
        foreach (string part in ClauseSplitRegex().Split(text))
        {
            string trimmed = part.Trim().Trim(',');
            if (trimmed.Length > 0)
            {
                yield return trimmed;
            }
        }
    }

    private static IEnumerable<string> SplitNames(string list) =>
        NameSplitRegex().Split(list).Select(StripQuotes).Where(n => n.Length > 0);

    private static string StripQuotes(string value) =>
        value.Trim().Trim('"', '\'', '“', '”', '‘', '’', '«', '»').Trim();

    private static string Normalize(string? request)
    {
        if (string.IsNullOrWhiteSpace(request))
        {
            return string.Empty;
        }

        string text = WhitespaceRegex().Replace(request.Trim(), " ");
        text = PoliteRegex().Replace(text, string.Empty);
        // Case is kept so pad, folder and card names stay as typed; every pattern matches case-insensitively.
        return text.TrimEnd('.', '!', '?', ' ');
    }

    private static string Lower(Group group) => group.Value.Trim().ToLowerInvariant();

    [GeneratedRegex(@"\s+", Options)]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"^(?:(?:please|can you|could you|would you|kindly|hey|maswadda)[ ,]+)+|[ ,]+please$", RegexOptions.IgnoreCase)]
    private static partial Regex PoliteRegex();

    [GeneratedRegex(@"^(?:delete|remove|erase|wipe|trash|destroy|purge|clear|drop)\b", Options)]
    private static partial Regex RefusalRegex();

    [GeneratedRegex(@"\s*(?:;|\bthen\b|\band then\b|,? and (?=(?:" + Verbs + @")\b))\s*", Options)]
    private static partial Regex ClauseSplitRegex();

    [GeneratedRegex(@"^(?:make|create|add|new)\s+(?:a\s+|an\s+)?(?:new\s+)?(?:sidebar\s+|pad\s+)?folder(?:\s+(?:called|named|titled))?\s+(?<name>.+?)(?:\s+(?:with|containing|for|and\s+(?:move|put|add))\s+(?<pads>.+))?$", Options)]
    private static partial Regex CreateFolderRegex();

    [GeneratedRegex(@"^(?:create|make|build|generate|turn|convert)\s+(?:a\s+|an\s+)?(?:new\s+)?(?:task\s?list|check\s?list|to-?do\s+list|todos?)(?:\s+card)?\s+(?:from|out\s+of|for)\s+(?<target>.+?)(?:\s+(?:called|named|titled)\s+(?<title>.+))?$", Options)]
    private static partial Regex ToTaskListFromRegex();

    [GeneratedRegex(@"^(?:turn|convert|change|make)\s+(?<target>.+?)\s+(?:in)?to\s+(?:a\s+|an\s+)?(?:task\s?list|check\s?list|to-?do\s+list)(?:\s+(?:called|named|titled)\s+(?<title>.+))?$", Options)]
    private static partial Regex ToTaskListIntoRegex();

    [GeneratedRegex(@"^(?:create|add|make|new)\s+(?:a\s+|an\s+)?(?:new\s+)?(?<type>text\s+note|note|task\s?list|check\s?list|to-?do\s+list|bullet\s+list|list|code\s+card|code\s+snippet|snippet)(?:\s+card)?\s+(?:called|titled|named)\s+(?<title>[^:]+?)(?:\s*:\s*(?<text>.+))?$", Options)]
    private static partial Regex CreateCardRegex();

    [GeneratedRegex(@"^(?:reset|clear|remove)\s+(?:the\s+)?(?:(?<part>background|border|outline|accent|text|font)\s+)?colou?rs?\s+(?:of|from|on)\s+(?<target>.+)$", Options)]
    private static partial Regex ColorResetRegex();

    [GeneratedRegex(@"^(?:set|change|make)\s+(?:the\s+)?(?<part>background|border|outline|accent|text|font)(?:\s+colou?r)?\s+(?:of|for|on)\s+(?<target>.+?)\s+(?:to\s+)?(?<color>#[0-9a-f]{3,6}|[\p{L}]+)$", Options)]
    private static partial Regex ColorOfRegex();

    [GeneratedRegex(@"^(?:colou?r|paint|make|set|turn|highlight)\s+(?<target>.+?)\s+(?:to\s+|in\s+|as\s+)?(?<color>#[0-9a-f]{3,6}|[\p{L}]+)(?:\s+(?<part>background|border|outline|accent|text|font))?$", Options)]
    private static partial Regex ColorRegex();

    [GeneratedRegex(@"^(?:move|shift|push|slide|nudge)\s+(?<target>.+?)\s+(?:to\s+the\s+|to\s+|towards\s+the\s+|toward\s+the\s+)?(?<dir>left|right|up|down)(?:\s+(?:by\s+)?(?<n>\d{1,4})\s*(?:px|pixels)?)?$", Options)]
    private static partial Regex MoveRegex();

    [GeneratedRegex(@"^(?:move|shift|push|slide|nudge)\s+(?<target>.+?)\s+(?:by\s+)?(?<n>\d{1,4})\s*(?:px|pixels)?\s+(?:to\s+the\s+|to\s+)?(?<dir>left|right|up|down)$", Options)]
    private static partial Regex MoveDistanceFirstRegex();

    [GeneratedRegex(@"^(?<verb>fold|collapse|minimi[sz]e|unfold|expand|open up)\s+(?<target>.+)$", Options)]
    private static partial Regex FoldRegex();

    [GeneratedRegex(@"^(?:mark|set|flag)\s+(?<target>.+?)\s+as\s+(?:a\s+)?(?<state>done|complete|completed|finished|checked|tasks?|to-?do|to do|todo|open|not done|undone|incomplete|unchecked|not\s+(?:a\s+)?tasks?|no\s+tasks?)$", Options)]
    private static partial Regex MarkAsRegex();

    [GeneratedRegex(@"^(?<verb>complete|finish|check off|tick off|tick|uncheck|reopen)\s+(?<target>.+)$", Options)]
    private static partial Regex TaskVerbRegex();

    [GeneratedRegex(@"^(?:make|turn)\s+(?<target>.+?)\s+(?:into\s+)?(?:a\s+)?tasks?$", Options)]
    private static partial Regex MakeTasksRegex();

    [GeneratedRegex(@"^(?:arrange|lay\s+out|layout|organi[sz]e|put|place|line\s+up|align|tidy|stack)\s+(?<target>.+?)\s+(?:in\s+|into\s+|as\s+|on\s+)?(?:a\s+|an\s+|one\s+)?(?<layout>grid|row|column|line|stack|horizontal(?:ly)?|vertical(?:ly)?)$", Options)]
    private static partial Regex ArrangeRegex();

    [GeneratedRegex(@"^(?:link|connect|join|chain|wire)\s+(?:up\s+)?(?<target>.+?)(?:\s+together)?(?<mode>\s+(?:in\s+a\s+chain|as\s+a\s+chain|to\s+the\s+first(?:\s+one)?|from\s+the\s+first(?:\s+one)?|as\s+a\s+hub|in\s+a\s+star))?$", Options)]
    private static partial Regex ConnectRegex();

    [GeneratedRegex(@"^(?:(?:the\s+)?(?<sel>selected)\s+)?(?:(?<type>[\p{L}\s]+?)\s+)?(?:cards?|notes?|items?)\s+(?:titled|named|called|containing|about|with|mentioning)\s+(?<text>.+)$", Options)]
    private static partial Regex TitledRegex();

    [GeneratedRegex(@"^(?:all\s+(?:of\s+)?(?:the\s+)?|every\s+|each\s+)", Options)]
    private static partial Regex AllPrefixRegex();

    [GeneratedRegex(@"^(?:the|my|our|a|an)\s+", Options)]
    private static partial Regex ArticleRegex();

    [GeneratedRegex(@"^(?:selected|highlighted|chosen|these|this)\b", Options)]
    private static partial Regex SelectedPrefixRegex();

    [GeneratedRegex(@"\s+(?:cards?|items?|elements?|ones?)$", Options)]
    private static partial Regex CardsSuffixRegex();

    [GeneratedRegex(@"^(?:(?<kind>open|unfinished|pending|remaining|incomplete|done|completed|finished)\s+)?tasks?$", Options)]
    private static partial Regex TaskWordRegex();

    [GeneratedRegex(@"^(?:these|those|the\s+selected|selected|all\s+(?:the\s+)?selected|them)\s+(?:pads?|boards?|scratchpads?)$|^them$", Options)]
    private static partial Regex TheseOrSelectedPadsRegex();

    [GeneratedRegex(@"^(?:this|the\s+current|current|the\s+open|my\s+current)\s*(?:pad|board|scratchpad)?$", Options)]
    private static partial Regex ThisPadRegex();

    [GeneratedRegex(@"^(?:the\s+)?(?:pads?|boards?|scratchpads?)\s+(?:called\s+|named\s+)?", Options)]
    private static partial Regex PadsPrefixRegex();

    [GeneratedRegex(@"\s*(?:,\s*and\s+|,|\band\b|&)\s*", Options)]
    private static partial Regex NameSplitRegex();
}
