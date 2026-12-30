using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Calendar;
using Maswadda.Application.Databases;
using Maswadda.Application.Elements;
using Maswadda.Application.Elements.Conversion;
using Maswadda.Application.LoadTests;
using Maswadda.Application.McpCards;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Application.Proposals;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.FillCard;

/// <summary>
/// The one place that says which cards ✦ fills and how (W18). The rule: a card is filled when what it stores is text or fields that a
/// person could have typed there. Every other type is in <see cref="LeftOut"/> with its reason, and a new type must get into one of both.
/// </summary>
public static partial class CardFills
{
    private const string ApiFields = """
        "method", "address" (without the query), "query" and "headers" (objects of name and value), and "body" (JSON or text) or "form" (an object of name and value)
        """;

    private static readonly ElementConversionRegistry Conversions = ElementConversionRegistry.CreateDefault();

    private static readonly FrozenDictionary<CanvasItemType, CardFill> All = new[]
    {
        new CardFill
        {
            Type = CanvasItemType.Text,
            What = "a plain text note",
            Instruction = "Write plain text without Markdown signs; a line that starts with \"- \" is a list item.",
            Read = s => AgentText.ToModel(AgentText.Note, s),
            Write = (_, answer, _) => FillResult.Fits(AgentText.ToStored(AgentText.Note, AgentText.Clean(AgentText.Note, answer)))
        },
        List(CanvasItemType.TaskList, AgentText.TaskList, "a task list", "Write one task per line as \"[ ] task\", or \"[x] task\" when it is done. Two more spaces before a line make it a part of the task above."),
        List(CanvasItemType.BulletList, AgentText.Bullets, "a bullet list", "Write one item per line as \"- item\". Two more spaces before a line put it below the item above."),
        new CardFill
        {
            Type = CanvasItemType.TreeView,
            What = "a tree, such as an outline or folders",
            Instruction = "Write one node per line, without bullets or lines between them. Each level is two more spaces before the text. The first line is the root.",
            Read = s => AgentText.ToModel(AgentText.Note, s),
            // The nested lines of a bullet list without the bullets, which is how a tree is stored.
            Write = (_, answer, _) => FillResult.Fits(AgentText.ToStored(AgentText.Bullets, AgentText.Clean(AgentText.Bullets, answer)))
        },
        new CardFill
        {
            Type = CanvasItemType.Table,
            What = "a table",
            Instruction = "Write one Markdown table: a header row, the line of dashes, then one line per row.",
            Read = s => TableElementCore.Load(s).ToMarkdown(string.Empty).Trim(),
            Write = (_, answer, clock) => Table(answer, clock)
        },
        new CardFill
        {
            Type = CanvasItemType.Mermaid,
            What = "a Mermaid diagram",
            Instruction = "Write Mermaid source. Its first line is the kind, such as flowchart TD, sequenceDiagram, classDiagram, stateDiagram-v2, erDiagram, gantt, pie or mindmap. "
                + "In a flowchart every label stands in double quotes: A[\"Start\"] --> B{\"Paid?\"} and B -->|yes| C[\"Ship\"].",
            Form = FillForm.Code,
            Read = s => MermaidElementCore.Load(s).Source,
            Write = (stored, answer, _) =>
            {
                MermaidElementCore core = MermaidElementCore.Load(stored);
                core.SetSource(answer.Trim('\n'));
                return Checked(core.Validate(), core.Save);
            }
        },
        new CardFill
        {
            Type = CanvasItemType.Latex,
            What = "one LaTeX formula",
            Instruction = "Write only the formula in LaTeX math, without $ signs, \\[ \\] or \\begin{document}.",
            Form = FillForm.Code,
            Read = s => LatexElementCore.Load(s).Source,
            Write = (stored, answer, _) =>
            {
                LatexElementCore core = LatexElementCore.Load(stored);
                core.SetSource(answer.Trim());
                return Checked(core.Validate(), core.Save);
            }
        },
        new CardFill
        {
            Type = CanvasItemType.DataViewer,
            What = "data as JSON or YAML",
            Instruction = "Write valid JSON, or YAML when the request or the content says YAML.",
            Form = FillForm.Code,
            Read = s => DataViewerElementCore.Load(s).Source,
            Write = (stored, answer, _) =>
            {
                DataViewerElementCore core = DataViewerElementCore.Load(stored);
                core.Source = answer.Trim('\n');
                core.DetectFormat();
                DataParseResult read = core.Parse();
                return read.IsValid ? FillResult.Fits(core.Save()) : FillResult.DoesNotFit(read.Error is { } error ? $"This is no valid {read.Format.ToString().ToUpperInvariant()}: {error}" : "There is no data in it.");
            }
        },
        new CardFill
        {
            Type = CanvasItemType.Calc,
            What = "a sheet of calculations that works out each line by itself",
            Instruction = "Write one step per line, without its result: \"price = 1200\", \"tax = price * 14%\", \"price + tax\". A name is one word. A line that starts with # is a remark.",
            Form = FillForm.Code,
            Read = s => AgentText.ToModel(AgentText.Note, s),
            Write = (_, answer, _) =>
            {
                string text = AgentText.Clean(AgentText.Note, answer);
                IReadOnlyList<CalcLine> lines = CalcSheet.Compute(text, _ => "1");
                int wrong = lines.ToList().FindIndex(l => l.Kind == CalcLineKind.Hint);
                return wrong >= 0 ? FillResult.DoesNotFit($"Line {wrong + 1} gives no answer: {lines[wrong].Shown}.")
                    : lines.Any(l => l.IsAnswer) ? FillResult.Fits(text) : FillResult.DoesNotFit("No line of it is a calculation.");
            }
        },
        new CardFill
        {
            Type = CanvasItemType.Assumptions,
            What = "a list of assumptions",
            Instruction = "Write one assumption per line as \"[open] sentence\"; [true] when it is proven, [wrong] when it is not so. "
                + "Below it, after three spaces, one line \"if wrong: what happens then\".",
            Read = s => AssumptionsElementCore.Load(s).ToPlainText(),
            Write = (_, answer, _) => Rows(AssumptionsElementCore.Load(answer))
        },
        new CardFill
        {
            Type = CanvasItemType.Steps,
            What = "steps, one after the other",
            Instruction = "Write one step per line: \"1. step\", \"2. step\". A second line below a step, after three spaces, is its note.",
            Read = s => StepsElementCore.Load(s).ToPlainText(),
            Write = (stored, answer, _) =>
            {
                StepsElementCore core = StepsElementCore.Load(answer);
                core.Mode = StepsElementCore.Load(stored).Mode;
                return Rows(core);
            }
        },
        new CardFill
        {
            Type = CanvasItemType.Phases,
            What = "the phases of a project, one after the other, each with its tasks",
            Instruction = "One field \"phases\": all phases of the card in order. Each has \"name\", \"tasks\" (a list of short texts, with \"[x] \" before a task that is done), "
                + "\"start\" and \"end\" (its first and last day, as yyyy-MM-dd or in the words of the request, only when the request or the card says them).",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Phases(s)),
            Shown = s => PhasesElementCore.Load(s).ToPlainText(),
            Write = Phases
        },
        new CardFill
        {
            Type = CanvasItemType.QrCode,
            What = "a QR code",
            Instruction = "Write only what the code holds: an address with https://, or a text.",
            Read = s => QrCodeElementCore.Load(s).Content,
            Write = (stored, answer, _) =>
            {
                QrCodeElementCore core = QrCodeElementCore.Load(stored);
                core.Content = answer.Trim();
                return core.Render() is { IsSuccess: false } failed ? FillResult.DoesNotFit(failed.Error ?? "No QR code can be made of it.") : FillResult.Fits(core.Save());
            }
        },
        new CardFill
        {
            Type = CanvasItemType.ColorPalette,
            What = "a colour palette",
            Instruction = "Write one colour per line as \"#RRGGBB name\", three to eight of them.",
            Read = s => string.Join('\n', ColorPaletteElementCore.Load(s).Swatches.Select(c => $"{c.Hex} {c.Name}".TrimEnd())),
            Write = (stored, answer, _) => Palette(stored, answer)
        },
        new CardFill
        {
            Type = CanvasItemType.Contact,
            What = "a contact",
            Instruction = "Fields: \"name\", \"role\", \"company\", \"phone\", \"email\", \"website\", \"notes\". Use only what the request or the content says; never invent a number or an address.",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Contact(s)),
            Shown = s => FillFields.Lines(Contact(s)),
            Write = (stored, answer, _) =>
            {
                FillFields fields = FillFields.Of(answer);
                ContactElementCore core = ContactElementCore.Load(stored);
                core.Name = fields.Text("name") ?? core.Name;
                core.Role = fields.Text("role") ?? core.Role;
                core.Company = fields.Text("company") ?? core.Company;
                core.Phone = fields.Text("phone") ?? core.Phone;
                core.Email = fields.Text("email") ?? core.Email;
                core.Website = fields.Text("website") ?? core.Website;
                core.Notes = fields.Text("notes") ?? core.Notes;
                fields.End();
                return core.Email.Length > 0 && !ContactElementCore.IsPlausibleEmail(core.Email) ? FillResult.DoesNotFit($"“{core.Email}” is no e-mail address.") : FillResult.Fits(core.Save());
            }
        },
        new CardFill
        {
            Type = CanvasItemType.Counter,
            What = "a counter or a progress bar",
            Instruction = "Fields: \"mode\" (\"counter\", or \"progress\" when there is a target), \"value\", \"step\" (how much one click adds), \"target\", \"unit\".",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Counter(s)),
            Shown = s => FillFields.Lines(Counter(s)),
            Write = (stored, answer, _) =>
            {
                const decimal most = 1_000_000_000_000;
                FillFields fields = FillFields.Of(answer);
                CounterElementCore core = CounterElementCore.Load(stored);
                core.Mode = fields.Choice<CounterMode>("mode") ?? core.Mode;
                core.Step = fields.Number("step", -most, most) ?? core.Step;
                core.Target = fields.Number("target", -most, most) ?? core.Target;
                core.Value = fields.Number("value", -most, most) ?? core.Value;
                core.Unit = fields.Text("unit") ?? core.Unit;
                fields.End();
                return FillResult.Fits(core.Save());
            }
        },
        new CardFill
        {
            Type = CanvasItemType.Timer,
            What = "a timer that the user starts",
            Instruction = "Fields: \"mode\" (\"countdown\", \"pomodoro\" or \"stopwatch\"), \"minutes\" (the length, or the focus time), \"breakMinutes\" (only for pomodoro).",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Timer(s)),
            Shown = s => FillFields.Lines(Timer(s)),
            Write = Timer
        },
        new CardFill
        {
            Type = CanvasItemType.Reminder,
            What = "a reminder",
            Instruction = "Fields: \"text\" (what to remember, without the time), \"when\" (the words of the request that say the time, copied as they are, such as \"tomorrow at 9\"), \"place\".",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Reminder(s)),
            Shown = s => FillFields.Lines(Reminder(s)),
            Write = Reminder
        },
        Dates(CanvasItemType.Calendar, "a calendar"),
        Dates(CanvasItemType.Agenda, "a list of appointments"),
        new CardFill
        {
            Type = CanvasItemType.TextDiff,
            What = "two texts that are compared",
            Instruction = "Fields: \"left\" and \"right\" (the texts), \"leftLabel\" and \"rightLabel\" (their short names).",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Diff(s)),
            Shown = s => FillFields.Lines(Diff(s)),
            Write = (stored, answer, _) =>
            {
                FillFields fields = FillFields.Of(answer);
                TextDiffElementCore core = TextDiffElementCore.Load(stored);
                core.Left = fields.Text("left") ?? core.Left;
                core.Right = fields.Text("right") ?? core.Right;
                core.LeftLabel = fields.Text("leftLabel") ?? core.LeftLabel;
                core.RightLabel = fields.Text("rightLabel") ?? core.RightLabel;
                fields.End();
                return FillResult.Fits(core.Save());
            }
        },
        new CardFill
        {
            Type = CanvasItemType.Command,
            What = "one command for Windows PowerShell, which the user reads before running it",
            Instruction = "Write only the command, without a prompt sign. Do not add a command that deletes or changes something the request does not name.",
            Form = FillForm.Code,
            Read = s => CommandElementCore.Load(s).Command,
            Write = (stored, answer, _) =>
            {
                CommandElementCore before = CommandElementCore.Load(stored);
                string command = answer.Trim();
                return command.Length > CommandElementCore.MaxCommand ? FillResult.DoesNotFit($"It is longer than {CommandElementCore.MaxCommand:N0} characters.")
                    : FillResult.Fits(new CommandElementCore(new CommandElementData { Command = command, Folder = before.Data.Folder }).Save());
            }
        },
        new CardFill
        {
            Type = CanvasItemType.ApiRequest,
            What = "one HTTP request, which the user sends",
            Instruction = $"Fields: {ApiFields}. Never write a password, key or token: write a variable such as {{{{token}}}}.",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Request(ApiRequestElementCore.Load(s).Data)),
            Shown = s => FillFields.Lines(Request(ApiRequestElementCore.Load(s).Data)),
            Write = (stored, answer, _) =>
            {
                FillFields fields = FillFields.Of(answer);
                (ApiRequestData data, string? note) = Request(fields, ApiRequestElementCore.Load(stored).Data);
                fields.End();
                return FillResult.Fits(new ApiRequestElementCore(data).Save(), note);
            }
        },
        new CardFill
        {
            Type = CanvasItemType.RequestChain,
            What = "HTTP requests that run one after the other, when the user starts them",
            Instruction = $"One field \"steps\": a list of the new steps. Each has \"name\", {ApiFields}, \"expect\" (the status it must give, such as \"200\") "
                + "and \"keep\" (an object: a name, and the path of its value in the answer, such as {\"token\": \"data.token\"}). A later step uses a kept value as {{token}}.",
            Form = FillForm.Json,
            OnlyAdds = true,
            Read = s => FillFields.Write(Chain(s)),
            Shown = s => FillFields.Lines(Chain(s)),
            Write = Chain
        },
        new CardFill
        {
            Type = CanvasItemType.Database,
            What = "one SQL query that only reads",
            Instruction = "Write one SELECT.", // the card's own Ask writes it, with the names of the tables
            Form = FillForm.Code,
            Read = s => DatabaseElementCore.Load(s).Data.Query,
            Write = (stored, answer, _) =>
            {
                DatabaseElementCore core = DatabaseElementCore.Load(stored);
                core.SetQuery(answer.Trim());
                return ReadOnlySql.Check(core.Data.Query, core.Data.Connection.Kind).Refusal is { } refusal ? FillResult.DoesNotFit(refusal) : FillResult.Fits(core.Save());
            },
            NotYet = s => DatabaseElementCore.Load(s).Data.Connection.IsComplete ? null : "Set up the connection of this card first."
        },
        new CardFill
        {
            Type = CanvasItemType.AgenticCode,
            What = "a job for a coding agent, which the user starts",
            Instruction = "Write the job as plain text: the goal in one sentence, then what must be true at the end, one short line each.",
            Read = s => AgenticCodeElementCore.Load(s).Job,
            Write = (stored, answer, _) =>
            {
                AgenticCodeElementCore core = AgenticCodeElementCore.Load(stored);
                core.Data.Job = answer.Trim();
                return core.Job.Length > AgenticCodeElementCore.MaxJob ? FillResult.DoesNotFit($"It is longer than {AgenticCodeElementCore.MaxJob:N0} characters.") : FillResult.Fits(core.Save());
            }
        },
        new CardFill
        {
            Type = CanvasItemType.Ssh,
            What = "the address of a server for SSH; the user connects",
            Instruction = "Write one line: \"ssh user@host\", with -p port when the request names one. Never write a password.",
            Form = FillForm.Code,
            Read = s => SshElementCore.Load(s) is { IsEmpty: false } core ? SshElementCore.Line(core.Data) : string.Empty,
            Write = (stored, answer, _) =>
            {
                SshElementCore core = SshElementCore.Load(stored);
                if (!SshElementCore.TryParse(answer.Trim(), core.Data, out SshElementData? data, out string? problem))
                {
                    return FillResult.DoesNotFit(problem);
                }

                core.Set(data);
                return FillResult.Fits(core.Save());
            }
        },
        new CardFill
        {
            Type = CanvasItemType.Terminal,
            What = "a terminal that the user starts",
            Instruction = $"Fields: \"shell\" (one of {string.Join(", ", TerminalElementCore.Shells)}) and \"folder\" (a full path from the request).",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Terminal(s)),
            Shown = s => FillFields.Lines(Terminal(s)),
            Write = Terminal
        },
        new CardFill
        {
            Type = CanvasItemType.LoadTest,
            What = "a load test of a web address, which the user starts",
            Instruction = "Fields: \"mode\" (\"load\", \"stress\" or \"benchmark\"), \"address\", \"requests\" (how many), \"atOnce\" (how many at the same time), \"upTo\" (the most at the same time, for stress), \"seconds\" (the limit).",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Load(s)),
            Shown = s => FillFields.Lines(Load(s)),
            Write = Load
        },
        new CardFill
        {
            Type = CanvasItemType.TestServer,
            What = "a web server on this PC for a folder, which the user starts",
            Instruction = "Fields: \"name\" (small letters, digits and -), \"folder\" (a full path from the request), \"https\" (true or false).",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Server(s)),
            Shown = s => FillFields.Lines(Server(s)),
            Write = Server
        },
        new CardFill
        {
            Type = CanvasItemType.Hook,
            What = "a hook: when the event linked to it happens, it does one thing. The user switches it on",
            Instruction = """
                Fields: "action", one of Notify (a message), AddCard (a new text card), AddLine (a line on the linked card), Tick (ticks the linked task), Colour, Move (the linked card comes here), Run (runs the linked card), Summarize, Translate, Tag, CreateIssue, TickWorked;
                "check", one of None, Contains (the event's text holds "checkText"), MondayToFriday, SundayToThursday, Wait (it acts "waitMinutes" later), Ask (a yes/no question in "checkText"); "checkText"; "waitMinutes"; "colour" as #RRGGBB.
                """,
            Form = FillForm.Json,
            Read = s => FillFields.Write(Hook(s)),
            Shown = s => FillFields.Lines(Hook(s)),
            Write = Hook
        },
        new CardFill
        {
            Type = CanvasItemType.Event,
            What = "an event that starts the hooks linked to it. The user switches it on",
            Instruction = """
                Fields: "kind", one of CardAdded, CardChanged, CardDeleted, TaskTicked, ListDone, PhaseStarted, PhaseFinished, AtTime (every day at "at"), Every (every "minutes"), TimerEnds, ReminderDue, FileNew, FileChanged, Commit, BranchChanged, BuildFailed, ReviewRequested, NewIssue, AgentFinished, TrainingStarted, TrainingFinished, MemoryRecovered, MovedToProcessor, DeviceFailed, McpConnected;
                "at" as HH:mm; "minutes"; "folder" (a full path from the request, for files and commits); "filter" (file names such as *.pdf); "repository" (its web address).
                """,
            Form = FillForm.Json,
            Read = s => FillFields.Write(Event(s)),
            Shown = s => FillFields.Lines(Event(s)),
            Write = Event
        },
        new CardFill
        {
            Type = CanvasItemType.McpTool,
            What = "the fields of a tool, which the user runs",
            Instruction = "The fields of the tool are described in the data. Use exactly their names; for a choice use one of its options.",
            Form = FillForm.Json,
            Read = s => FillFields.Write(Tool(s)),
            Shown = s => FillFields.Lines(Tool(s)),
            Write = Tool,
            About = s => string.Join('\n', McpToolForm.Read(McpToolElementCore.Load(s).Data.Schema).Select(Describe)),
            NotYet = s => !McpToolElementCore.Load(s).Data.HasTool ? "Choose a tool on this card first."
                : McpToolForm.Read(McpToolElementCore.Load(s).Data.Schema).Count == 0 ? "This tool has no fields to fill." : null
        }
    }.ToFrozenDictionary(f => f.Type);

    /// <summary>The types without ✦, and why.</summary>
    public static IReadOnlyDictionary<CanvasItemType, string> LeftOut { get; } = new Dictionary<CanvasItemType, string>
    {
        [CanvasItemType.Secret] = "it holds a secret",
        [CanvasItemType.Account] = "it shows a sign-in of this PC",
        [CanvasItemType.Image] = "it is a picture",
        [CanvasItemType.Audio] = "it is a recording",
        [CanvasItemType.Video] = "it is a video",
        [CanvasItemType.Pdf] = "it is a file",
        [CanvasItemType.File] = "it is a file",
        [CanvasItemType.Gif] = "it is a picture",
        [CanvasItemType.Sticker] = "it is a picture",
        [CanvasItemType.VideoSticker] = "it is a video",
        [CanvasItemType.Ink] = "it is a drawing",
        [CanvasItemType.FolderShortcut] = "it opens a folder of this PC",
        [CanvasItemType.AppShortcut] = "it opens an app of this PC",
        [CanvasItemType.BoardPortal] = "it opens a pad",
        [CanvasItemType.Link] = "a model would guess the address, and the card loads its page at once",
        [CanvasItemType.Ruler] = "it measures the screen",
        [CanvasItemType.ScreenGif] = "it records the screen",
        [CanvasItemType.Mail] = "it shows mail",
        [CanvasItemType.TeamsChat] = "it shows a conversation",
        [CanvasItemType.Repository] = "it shows a repository",
        [CanvasItemType.Project] = "it shows a project",
        [CanvasItemType.TodoFinder] = "it shows what a folder holds",
        [CanvasItemType.ClipboardShelf] = "it holds what was copied",
        [CanvasItemType.Chat] = "it is a conversation with a model itself",
        [CanvasItemType.ExplainError] = "its text is an error that was pasted, and its answer is a model's already",
        [CanvasItemType.Environment] = "it only shows which environment is chosen",
        [CanvasItemType.Deploy] = "it holds published files, and only the user puts something on a server",
        [CanvasItemType.Panel] = "it holds other cards, and each of them is filled by itself"
    }.ToFrozenDictionary();

    /// <summary>How the card is filled; null for a card without ✦. A Code card is asked for its own language.</summary>
    public static CardFill? Of(CanvasItemType type, string? codeLanguage = null) =>
        type == CanvasItemType.Code ? Code(codeLanguage) : All.GetValueOrDefault(type);

    public static bool Has(CanvasItemType type) => type == CanvasItemType.Code || All.ContainsKey(type);

    private static CardFill Code(string? language)
    {
        bool isMarkdown = CodeLanguages.IsMarkdown(language);
        string? name = language is null or CodeLanguages.PlainText or CodeLanguages.Auto ? null : CodeLanguages.All.FirstOrDefault(l => l.Id == language).Name ?? language;
        return new CardFill
        {
            Type = CanvasItemType.Code,
            What = isMarkdown ? "a page in Markdown" : name is null ? "code" : $"{name} code",
            Instruction = isMarkdown ? "Write Markdown: headings, lists, tables, tasks and code blocks where they help."
                : $"Write complete code that can be used as it is{(name is null ? ", in the language the request names" : $", in {name} unless the request names another language")}. Keep names in English.",
            Form = isMarkdown ? FillForm.Text : FillForm.Code,
            Read = s => (s ?? string.Empty).ReplaceLineEndings("\n"),
            Write = (_, answer, _) => FillResult.Fits(answer.Trim('\n'))
        };
    }

    private static CardFill List(CanvasItemType type, string kind, string what, string instruction) => new()
    {
        Type = type,
        What = what,
        Instruction = instruction,
        Read = s => AgentText.ToModel(kind, s),
        Write = (_, answer, _) => AgentText.Clean(kind, answer) is { Length: > 0 } list ? FillResult.Fits(AgentText.ToStored(kind, list)) : FillResult.DoesNotFit("There is no line for the list in it.")
    };

    private static FillResult Checked(IReadOnlyList<ElementDiagnostic> found, Func<string> save) =>
        found.FirstOrDefault(d => d.IsError) is { } error ? FillResult.DoesNotFit(error.ToString()) : FillResult.Fits(save());

    private static FillResult Rows<TData, TRow>(TextRowsCore<TData, TRow> core)
        where TData : class
        where TRow : TextRow, new() =>
        core.Rows.All(r => r.IsBlank) ? FillResult.DoesNotFit("There is no line for the card in it.") : FillResult.Fits(core.Save());

    private static FillResult Table(string answer, IDateTimeProvider clock)
    {
        ElementContent content = ContentTextParser.Parse(answer);
        if (content.Blocks.Count == 0 || content.Blocks.Any(b => b is not TableRowBlock))
        {
            return FillResult.DoesNotFit("The answer is not one Markdown table.");
        }

        ContentImportResult read = Conversions.Find(CanvasItemType.Table)!.FromContent(content, new ElementConversionContext(clock));
        return read.IsAccepted && read.Data!.TextContent is { } text ? FillResult.Fits(text) : FillResult.DoesNotFit(read.Rejection ?? "No table can be made of it.");
    }

    private static FillResult Palette(string? stored, string answer)
    {
        ColorPaletteElementCore core = ColorPaletteElementCore.Load(stored);
        Dictionary<string, string> ids = core.Data.Swatches.GroupBy(s => s.Hex, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Id, StringComparer.OrdinalIgnoreCase);
        List<PaletteSwatch> next = [];
        foreach (string line in answer.Split('\n').Select(l => ListMark().Replace(l, string.Empty).Trim()).Where(l => l.Length > 0))
        {
            Match read = Colour().Match(line);
            if (!read.Success)
            {
                return FillResult.DoesNotFit($"“{line}” is not a colour with its name, such as \"#2563EB blue\".");
            }

            string hex = ColorValue.Parse(read.Groups[1].Value).ToHex();
            string name = read.Groups[2].Value.Trim();
            next.Add(new PaletteSwatch { Id = ids.Remove(hex, out string? id) ? id : ElementIds.New(), Hex = hex, Name = name.Length == 0 ? null : name });
        }

        ColorPaletteElementData data = core.Data;
        return FillResult.Fits(new ColorPaletteElementCore(new ColorPaletteElementData
        {
            Swatches = next,
            ContrastForegroundId = next.Exists(s => s.Id == data.ContrastForegroundId) ? data.ContrastForegroundId : null,
            ContrastBackgroundId = next.Exists(s => s.Id == data.ContrastBackgroundId) ? data.ContrastBackgroundId : null
        }).Save());
    }

    private static JsonObject Contact(string? stored)
    {
        ContactElementCore core = ContactElementCore.Load(stored);
        return Filled(("name", core.Name), ("role", core.Role), ("company", core.Company), ("phone", core.Phone), ("email", core.Email), ("website", core.Website), ("notes", core.Notes));
    }

    private static JsonObject Counter(string? stored)
    {
        CounterElementCore core = CounterElementCore.Load(stored);
        JsonObject fields = Filled(("mode", core.Mode.ToString().ToLowerInvariant()), ("unit", core.Unit));
        fields["value"] = core.Value;
        fields["step"] = core.Step;
        if (core.Mode == CounterMode.Progress)
        {
            fields["target"] = core.Target;
        }

        return fields;
    }

    private static JsonObject Diff(string? stored)
    {
        TextDiffElementCore core = TextDiffElementCore.Load(stored);
        return Filled(("leftLabel", core.LeftLabel), ("left", core.Left), ("rightLabel", core.RightLabel), ("right", core.Right));
    }

    private static JsonObject Timer(string? stored)
    {
        TimerElementData data = TimerElementCore.Load(stored, NoClock.Instance).Data;
        var fields = new JsonObject { ["mode"] = data.Mode.ToString().ToLowerInvariant() };
        if (data.Mode != TimerMode.Stopwatch)
        {
            fields["minutes"] = Math.Round((data.Mode == TimerMode.Pomodoro ? data.FocusSeconds : data.CountdownSeconds) / 60m, 2);
        }

        if (data.Mode == TimerMode.Pomodoro)
        {
            fields["breakMinutes"] = Math.Round(data.BreakSeconds / 60m, 2);
        }

        return fields;
    }

    private static FillResult Timer(string? stored, string answer, IDateTimeProvider clock)
    {
        const decimal most = TimerElementCore.MaxDurationSeconds / 60;
        const decimal least = 1m / 60;
        FillFields fields = FillFields.Of(answer);
        TimerElementCore core = TimerElementCore.Load(stored, clock);
        TimerMode mode = fields.Choice<TimerMode>("mode") ?? core.Mode;
        decimal? minutes = fields.Number("minutes", least, most);
        decimal? pause = fields.Number("breakMinutes", least, most);
        fields.End();
        switch (mode)
        {
            case TimerMode.Countdown when (minutes ?? (core.Mode == TimerMode.Countdown ? core.Data.CountdownSeconds / 60m : null)) is { } length:
                core.SetCountdown(TimeSpan.FromSeconds((double)Math.Round(length * 60)));
                break;
            case TimerMode.Countdown:
                return FillResult.DoesNotFit("The answer does not say how long the countdown is.");
            case TimerMode.Pomodoro:
                core.SetPomodoro(TimeSpan.FromSeconds((double)Math.Round((minutes ?? (core.Data.FocusSeconds / 60m)) * 60)), TimeSpan.FromSeconds((double)Math.Round((pause ?? (core.Data.BreakSeconds / 60m)) * 60)));
                break;
            default:
                core.SetMode(TimerMode.Stopwatch);
                break;
        }

        return FillResult.Fits(core.Save());
    }

    private static JsonObject Reminder(string? stored)
    {
        ReminderElementCore core = ReminderElementCore.Load(stored, NoClock.Instance);
        JsonObject fields = Filled(("text", core.Text), ("when", core.DueLocal.ToString(core.IsAllDay ? DayForm : MomentForm, CultureInfo.InvariantCulture)), ("place", core.Place));
        if (core.Data.Repeat != ReminderRepeat.None)
        {
            fields["repeats"] = AgentTimes.Repeats(core.Data.Repeat);
        }

        return fields;
    }

    private static FillResult Reminder(string? stored, string answer, IDateTimeProvider clock)
    {
        FillFields fields = FillFields.Of(answer);
        ReminderElementCore core = ReminderElementCore.Load(stored, clock);
        core.SetText(fields.Text("text") ?? core.Text);
        core.SetPlace(fields.Text("place") ?? core.Place);
        _ = fields.Text("repeats"); // said by "when"
        if (fields.Text("when") is { Length: > 0 } when && when != Reminder(stored)["when"]!.GetValue<string>())
        {
            ReadMoment at = When(when, clock);
            core.SetAllDay(!at.HasTime);
            core.RescheduleLocal(at.Value);
            core.SetRepeat(at.Repeat);
        }

        fields.End();
        return FillResult.Fits(core.Save());
    }

    private static JsonObject Phases(string? stored) => new()
    {
        ["phases"] = new JsonArray([.. PhasesElementCore.Load(stored).Filled.Select(p =>
        {
            var tasks = new JsonArray([.. p.SavedTasks.Select(t => (JsonNode)(t.Done ? "[x] " : string.Empty) + t.Text)]);
            JsonObject phase = Filled(("name", p.Text), ("start", p.Start?.ToString(DayForm, CultureInfo.InvariantCulture)), ("end", p.End?.ToString(DayForm, CultureInfo.InvariantCulture)));
            phase["tasks"] = tasks;
            return phase;
        })])
    };

    /// <summary>A phase of the same name stays the same phase, so filling the card does not move the project.</summary>
    private static FillResult Phases(string? stored, string answer, IDateTimeProvider clock)
    {
        FillFields fields = FillFields.Of(answer);
        PhasesElementCore core = PhasesElementCore.Load(stored);
        List<PhaseFill> phases = [];
        foreach (FillFields one in fields.Items("phases") ?? [])
        {
            string name = one.Text("name") ?? string.Empty;
            List<string> tasks = one.Node("tasks") switch
            {
                null => [],
                JsonArray list when list.All(t => t is JsonValue v && v.GetValueKind() == JsonValueKind.String) => [.. list.Select(t => t!.GetValue<string>())],
                _ => throw new FillFieldException($"The tasks of “{name}” are not a list of texts.")
            };
            phases.Add(new PhaseFill(name, tasks, Day(one, "start"), Day(one, "end")));
            one.End();
        }

        fields.End();
        return core.Fill(phases) ? FillResult.Fits(core.Save()) : FillResult.DoesNotFit("There is no phase for the card in it.");

        DateOnly? Day(FillFields one, string field) => one.Text(field) is { Length: > 0 } words ? DateOnly.FromDateTime(When(words, clock).Value) : null;
    }

    private const string DayForm = "yyyy-MM-dd";
    private const string MomentForm = "yyyy-MM-dd HH:mm";

    /// <summary>The words by the app's own rules for dates: a model that works out a date itself is often wrong.</summary>
    private static ReadMoment When(string words, IDateTimeProvider clock)
    {
        DateTime now = TimeZoneInfo.ConvertTime(clock.UtcNow, TimeZoneInfo.Local).DateTime;
        if (DateTime.TryParseExact(words, [MomentForm, "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd'T'HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime moment))
        {
            return new ReadMoment(moment, true, ReminderRepeat.None);
        }

        return DateTime.TryParseExact(words, DayForm, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day) ? new ReadMoment(day, false, ReminderRepeat.None)
            : DateWords.ReadWhen(words, now) ?? throw new FillFieldException($"“{words}” is not a clear time. Say the day and the hour, such as \"tomorrow at 9\".");
    }

    private static CardFill Dates(CanvasItemType type, string what) => new()
    {
        Type = type,
        What = what,
        Instruction = "One field \"events\": a list of the new appointments. Each has \"title\", \"when\" (the words of the request that say its day and time, copied as they are, such as \"Sunday at 14:00\"), "
            + "\"minutes\" (how long, when the request says it) and \"place\".",
        Form = FillForm.Json,
        OnlyAdds = true,
        Read = s => CalendarElementCore.Load(s).ToPlainText(),
        Write = (stored, answer, clock) =>
        {
            FillFields fields = FillFields.Of(answer);
            IReadOnlyList<FillFields> events = fields.Items("events") ?? [];
            fields.End();
            if (events.Count == 0)
            {
                return FillResult.DoesNotFit("There is no appointment in the answer.");
            }

            CalendarElementCore core = CalendarElementCore.Load(stored);
            foreach (FillFields one in events)
            {
                string title = one.Text("title") is { Length: > 0 } text ? text : throw new FillFieldException("An appointment in the answer has no title.");
                ReadMoment at = When(one.Text("when") ?? string.Empty, clock);
                int? minutes = one.Whole("minutes", 1, 24 * 60);
                string? place = one.Text("place");
                one.End();
                if (!core.Save(
                    new CalendarEvent
                    {
                        Title = title,
                        Day = at.HasTime ? null : DateOnly.FromDateTime(at.Value),
                        StartUtc = at.HasTime ? ReminderElementCore.FromLocal(at.Value, TimeZoneInfo.Local) : default,
                        DurationMinutes = at.HasTime ? minutes ?? 60 : null,
                        Place = string.IsNullOrEmpty(place) ? null : place,
                        Repeat = at.Repeat,
                        AlertMinutesBefore = 0
                    },
                    clock))
                {
                    return FillResult.DoesNotFit("The calendar is full.");
                }
            }

            return FillResult.Fits(core.Save());
        }
    };

    private static JsonObject Filled(params (string Name, string? Value)[] fields)
    {
        var result = new JsonObject();
        foreach ((string name, string? value) in fields)
        {
            if (!string.IsNullOrEmpty(value))
            {
                result[name] = value;
            }
        }

        return result;
    }

    [GeneratedRegex(@"^(?:[-*•]|\d+[.)])\s+")]
    private static partial Regex ListMark();

    [GeneratedRegex(@"^(#(?:[0-9A-Fa-f]{6}|[0-9A-Fa-f]{3}))(?![0-9A-Fa-f])[\s:,–-]*(.*)$")]
    private static partial Regex Colour();

    /// <summary>For reading a stored card: nothing that is read here asks for the time.</summary>
    private sealed class NoClock : IDateTimeProvider
    {
        public static readonly NoClock Instance = new();

        public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
    }
}
