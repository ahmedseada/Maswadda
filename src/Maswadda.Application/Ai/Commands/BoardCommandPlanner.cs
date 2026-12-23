using System.Text;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ai.Commands;

/// <summary>
/// Turns a natural-language request into a validated command plan (S-D2): the built-in grammar first (instant, no
/// model), then the tiny chat model through the text-assistant port, and every plan through
/// <see cref="BoardCommandValidator"/>. Unknown or ambiguous requests get a clarifying question, never a guess.
/// </summary>
public sealed class BoardCommandPlanner
{
    public const int MaxRequestLength = 500;

    private readonly IAiTextAssistant? _textAssistant;

    public BoardCommandPlanner(IAiTextAssistant? textAssistant = null)
    {
        _textAssistant = textAssistant;
    }

    /// <summary>Can the model help with requests the grammar doesn't know (for the "can run" line in the UI).</summary>
    public AiTextModelStatus GetModelStatus() =>
        _textAssistant?.GetTextModelStatus()
        ?? AiTextModelStatus.Unavailable("No AI text assistant is available in this build.");

    public async Task<BoardCommandOutcome> PlanAsync(string? request, BoardCommandBoardState? board, CancellationToken ct = default)
    {
        string text = (request ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            return BoardCommandOutcome.Clarify("Type what you want to change on this pad.");
        }

        if (text.Length > MaxRequestLength)
        {
            return BoardCommandOutcome.Clarify($"That request is too long (at most {MaxRequestLength} characters). Ask for one or two changes at a time.");
        }

        BoardCommandGrammarResult grammar = BoardCommandGrammar.Parse(text);
        switch (grammar.Status)
        {
            case BoardCommandGrammarStatus.Refused:
                return BoardCommandOutcome.Reject(grammar.Message ?? BoardCommandGrammar.RefusalMessage);
            case BoardCommandGrammarStatus.NeedsClarification:
                return BoardCommandOutcome.Clarify(grammar.Message ?? "Could you say that more precisely?");
            case BoardCommandGrammarStatus.Matched when grammar.Plan is not null:
            {
                BoardCommandValidation validation = BoardCommandValidator.Validate(grammar.Plan);
                return validation.IsValid
                    ? BoardCommandOutcome.ForPlan(new BoardCommandPlan(text, validation.Steps, BoardCommandPlanSource.Grammar))
                    : BoardCommandOutcome.Clarify(DescribeErrors(validation));
            }
        }

        AiTextModelStatus status = GetModelStatus();
        if (!status.CanRun || _textAssistant is null)
        {
            return BoardCommandOutcome.Clarify(
                "I don't know that phrasing, and the AI model that could interpret it isn't available. Try one of these:",
                $"AI model not available: {status.Message} Using the built-in grammar only.");
        }

        AiResult<string> reply = await _textAssistant.GenerateAsync(BuildModelRequest(text, board), ct).ConfigureAwait(false);
        if (!reply.IsSuccess)
        {
            return BoardCommandOutcome.Clarify(
                "I couldn't interpret that request. Try one of these phrasings:",
                $"The AI model couldn't run: {reply.Message} Using the built-in grammar only.");
        }

        string modelNote = $"Planned by {status.ModelName ?? "the tiny model"}. Check the preview before running.";
        BoardCommandValidation modelPlan = BoardCommandValidator.ValidateJson(reply.Value);
        if (modelPlan.Clarification is not null)
        {
            return BoardCommandOutcome.Clarify(modelPlan.Clarification, $"Asked by {status.ModelName ?? "the tiny model"}.");
        }

        if (modelPlan.IsUnsafe)
        {
            return BoardCommandOutcome.Reject(
                "That would need an action Ask Maswadda never takes (deleting, running programs or changing settings). Do it by hand so you see exactly what happens.",
                modelPlan.Errors.FirstOrDefault());
        }

        return modelPlan.IsValid
            ? BoardCommandOutcome.ForPlan(new BoardCommandPlan(text, modelPlan.Steps, BoardCommandPlanSource.Model), modelNote)
            : BoardCommandOutcome.Clarify($"I couldn't turn that into a safe change: {DescribeErrors(modelPlan)} Try rephrasing, for example:", modelNote);
    }

    /// <summary>The structured request sent to the tiny model: the action schema, examples, the pad summary and the request.</summary>
    public static AiTextRequest BuildModelRequest(string request, BoardCommandBoardState? board) =>
        new(BuildUserPrompt(request, board))
        {
            SystemPrompt = SystemPrompt,
            Kind = AiPromptKind.Structured,
            UsePadPersona = false,
            ExpectJson = true,
            MaxTokens = 360,
            Temperature = 0f,
            OperationName = "Ask Maswadda"
        };

    /// <summary>The planner's fixed system prompt (actions come from <see cref="BoardCommandCatalog"/>).</summary>
    public static string SystemPrompt { get; } =
        "You turn a request about the user's note board into a JSON command plan. Use ONLY these actions:\n"
        + BoardCommandCatalog.DescribeForModel()
        + "target: {\"scope\":\"selected|all\",\"type\":\"note|code|image|link|tasklist|bullets|tree|pdf|audio|video|file\",\"filter\":\"tasks|open_tasks|done_tasks|not_tasks\",\"titleContains\":\"text\"} (type, filter and titleContains are optional).\n"
        + "Reply with JSON only, no prose: {\"steps\":[{\"action\":\"...\",\"target\":{...},\"args\":{...}}]}\n"
        + "If the request is unclear, names cards you cannot identify, or needs anything not listed (for example deleting), reply {\"clarify\":\"one short question\"}.\n"
        + "Examples:\n"
        + "move all tasks to the right -> {\"steps\":[{\"action\":\"card.move\",\"target\":{\"scope\":\"all\",\"filter\":\"tasks\"},\"args\":{\"direction\":\"right\"}}]}\n"
        + "make every image card blue -> {\"steps\":[{\"action\":\"format.color\",\"target\":{\"scope\":\"all\",\"type\":\"image\"},\"args\":{\"color\":\"blue\"}}]}\n"
        + "paint the cards that mention budget green -> {\"steps\":[{\"action\":\"format.color\",\"target\":{\"scope\":\"all\",\"titleContains\":\"budget\"},\"args\":{\"color\":\"green\"}}]}\n"
        + "collapse the selection and mark it done -> {\"steps\":[{\"action\":\"card.fold\",\"target\":{\"scope\":\"selected\"},\"args\":{\"state\":\"fold\"}},{\"action\":\"card.task\",\"target\":{\"scope\":\"selected\"},\"args\":{\"state\":\"done\"}}]}\n"
        + "put Physics and Notes in a folder named School -> {\"steps\":[{\"action\":\"pad.folder.create\",\"args\":{\"name\":\"School\",\"pads\":[\"Physics\",\"Notes\"]}}]}\n"
        + "get rid of the old cards -> {\"clarify\":\"Ask Maswadda doesn't delete cards. Which change did you want instead?\"}";

    private static string BuildUserPrompt(string request, BoardCommandBoardState? board)
    {
        var sb = new StringBuilder();
        if (board is not null)
        {
            sb.Append("Pad: ").Append(board.BoardTitle).Append(". ");
            sb.Append(board.Items.Count).Append(" cards");
            string types = DescribeTypes(board.Items);
            if (types.Length > 0)
            {
                sb.Append(" (").Append(types).Append(')');
            }

            int selected = board.Items.Count(i => i.IsSelected);
            int tasks = board.Items.Count(i => i.IsTask);
            sb.Append(". Selected: ").Append(selected).Append(". Tasks: ").Append(tasks).Append(".\n");
            List<string> pads = board.Pads.Select(p => p.Title).Take(30).ToList();
            if (pads.Count > 0)
            {
                sb.Append("Pads: ").Append(string.Join(", ", pads)).Append(".\n");
            }

            if (board.Folders.Count > 0)
            {
                sb.Append("Folders: ").Append(string.Join(", ", board.Folders.Select(f => f.Name).Take(20))).Append(".\n");
            }
        }

        sb.Append("Request: ").Append(request.Trim());
        return sb.ToString();
    }

    private static string DescribeTypes(IReadOnlyList<BoardCommandItemState> items) =>
        string.Join(", ", items
            .GroupBy(i => i.Type)
            .OrderByDescending(g => g.Count())
            .Take(6)
            .Select(g => $"{g.Count()} {BoardCommandCatalog.DescribeItemType(g.Key, g.Count() != 1)}"));

    private static string DescribeErrors(BoardCommandValidation validation) =>
        validation.Errors.Count == 0 ? "the plan was empty." : validation.Errors[0];

    internal static bool IsTextBearing(CanvasItemType type) =>
        type is CanvasItemType.Text or CanvasItemType.Code or CanvasItemType.BulletList or CanvasItemType.TaskList
            or CanvasItemType.TreeView or CanvasItemType.Markdown or CanvasItemType.Callout;
}
