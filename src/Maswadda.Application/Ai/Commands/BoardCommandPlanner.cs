using System.Text;
using Maswadda.Application.Ai.Prompts;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;

namespace Maswadda.Application.Ai.Commands;

/// <summary>
/// Turns a natural-language request into a command plan: a chat model reads every request through the text-assistant port
/// (Idrak), and <see cref="BoardCommandValidator"/> checks its plan. Maswadda reads nothing of the request itself; without a
/// model there is no plan.
/// </summary>
public sealed class BoardCommandPlanner
{
    public const int MaxRequestLength = 500;

    private readonly IAiTextAssistant? _textAssistant;

    public BoardCommandPlanner(IAiTextAssistant? textAssistant = null)
    {
        _textAssistant = textAssistant;
    }

    /// <summary>The model that reads requests, or why it cannot run and what is needed.</summary>
    public AiTextModelStatus GetModelStatus() =>
        _textAssistant?.GetTextModelStatus()
        ?? AiTextModelStatus.Unavailable("No AI text assistant is available in this build.");

    /// <summary>Plans <paramref name="request"/>; <paramref name="modelPath"/> is an installed model chosen for this request, and with
    /// <paramref name="think"/> a model that can reason does so first.</summary>
    public async Task<BoardCommandOutcome> PlanAsync(string? request, BoardCommandBoardState? board, CancellationToken ct = default, string? modelPath = null, bool think = false, IProgress<string>? preview = null)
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

        AiTextModelStatus status = GetModelStatus();
        if (_textAssistant is null || (modelPath is null && !status.CanRun))
        {
            return BoardCommandOutcome.NoModel(status.Message);
        }

        AiResult<string> reply = await _textAssistant.GenerateAsync(BuildModelRequest(text, board, think) with { ModelPath = modelPath, Preview = preview }, ct).ConfigureAwait(false);
        if (!reply.IsSuccess)
        {
            return BoardCommandOutcome.NoModel($"The AI model couldn't run, so there is no plan. {reply.Message}");
        }

        string model = modelPath is null ? status.ModelName ?? "the chat model" : Path.GetFileName(modelPath.TrimEnd('/', '\\'));
        BoardCommandValidation plan = BoardCommandValidator.ValidateJson(reply.Value);
        if (plan.Clarification is not null)
        {
            return BoardCommandOutcome.Clarify(plan.Clarification, $"Asked by {model}.");
        }

        if (plan.HasUnlistedAction)
        {
            return BoardCommandOutcome.Reject(
                "The model answered with something Ask Maswadda can't do, so nothing will change. It never deletes cards, runs programs or changes settings.",
                $"{model}: {plan.Errors[0]}");
        }

        return plan.IsValid
            ? BoardCommandOutcome.ForPlan(new BoardCommandPlan(text, plan.Steps), $"Planned by {model}. AI can misread a request: check the preview before running.")
            : BoardCommandOutcome.Clarify($"The model's answer was not a clear plan, so nothing will change: {plan.Errors[0]} Try other words, for example:", $"Answered by {model}.");
    }

    /// <summary>The structured request sent to the chat model: the action schema, examples, the pad summary and the request.</summary>
    public static AiTextRequest BuildModelRequest(string request, BoardCommandBoardState? board, bool think = false) =>
        new(BuildUserPrompt(request, board))
        {
            SystemPrompt = SystemPrompt,
            Kind = AiPromptKind.Structured,
            UsePadPersona = false,
            ExpectJson = true,
            Think = think,
            MaxTokens = think ? 2048 : 360,
            Temperature = 0f,
            OperationName = "Ask Maswadda"
        };

    /// <summary>The planner's fixed system prompt (actions come from <see cref="BoardCommandCatalog"/>).</summary>
    public static string SystemPrompt { get; } =
        "You turn a request about the user's note board, in any language, into a JSON command plan. Use ONLY these actions:\n"
        + BoardCommandCatalog.DescribeForModel()
        + "target: {\"scope\":\"all|selected\",\"type\":\"" + string.Join('|', BoardCommandCatalog.TargetTypes.Keys) + "\",\"filter\":\"" + string.Join('|', BoardCommandCatalog.TargetFilters.Keys) + "\",\"titleContains\":\"text\"} (type, filter and titleContains are optional).\n"
        + "How to choose the target:\n"
        + "- scope is \"all\" unless the request itself says selected, picked, chosen, these, this or the selection; that some cards are selected on the pad does not matter. A kind of card (\"the photos\", \"my code\") or a card's name always means \"all\".\n"
        + "- type is the kind of card: photos and pictures are image, snippets are code, links and web pages are link, text cards are note, checklists are tasklist.\n"
        + "- Tasks and to-dos are a filter, not a type: \"tasks\", unfinished ones \"open_tasks\", finished ones \"done_tasks\".\n"
        + "- A card called by its name: titleContains with that name.\n"
        + "How to choose the action:\n"
        + "- card.task with state task turns cards into tasks, done finishes them, open means not done, none means it is a plain card again.\n"
        + "- A new list with items is card.create with type tasklist and one item per line in text. card.to_tasklist is only for a note that is already there.\n"
        + "- In card.create the title is only the name; what follows a colon or \"with\" is the text.\n"
        + "- Hiding or showing what is inside cards is card.fold. Several changes are several steps, each with its own full target.\n"
        + "Reply with JSON only, no prose: {\"steps\":[{\"action\":\"...\",\"target\":{...},\"args\":{...}}]}\n"
        + "If the request is unclear, names cards you cannot identify, or needs anything not listed, reply {\"clarify\":\"one short question\"}.\n"
        + "You cannot delete, remove or clear cards. When any part of the request asks for that, plan nothing and reply {\"clarify\":\"...\"} saying that you can't.\n"
        + "Examples:\n"
        + "move all tasks to the right -> {\"steps\":[{\"action\":\"card.move\",\"target\":{\"scope\":\"all\",\"filter\":\"tasks\"},\"args\":{\"direction\":\"right\"}}]}\n"
        + "make every image card blue -> {\"steps\":[{\"action\":\"format.color\",\"target\":{\"scope\":\"all\",\"type\":\"image\"},\"args\":{\"color\":\"blue\"}}]}\n"
        + "paint the cards that mention budget green -> {\"steps\":[{\"action\":\"format.color\",\"target\":{\"scope\":\"all\",\"titleContains\":\"budget\"},\"args\":{\"color\":\"green\"}}]}\n"
        + "collapse the selection and mark it done -> {\"steps\":[{\"action\":\"card.fold\",\"target\":{\"scope\":\"selected\"},\"args\":{\"state\":\"fold\"}},{\"action\":\"card.task\",\"target\":{\"scope\":\"selected\"},\"args\":{\"state\":\"done\"}}]}\n"
        + "move the audio cards up and make them grey -> {\"steps\":[{\"action\":\"card.move\",\"target\":{\"scope\":\"all\",\"type\":\"audio\"},\"args\":{\"direction\":\"up\"}},{\"action\":\"format.color\",\"target\":{\"scope\":\"all\",\"type\":\"audio\"},\"args\":{\"color\":\"gray\"}}]}\n"
        + "new checklist Packing: socks, charger -> {\"steps\":[{\"action\":\"card.create\",\"args\":{\"type\":\"tasklist\",\"title\":\"Packing\",\"text\":\"socks\\ncharger\"}}]}\n"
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

        // Small models follow a rule best right beside the request; far above it, they aim at the selection too often.
        sb.Append("Use scope \"all\", or \"selected\" only when the request speaks of the selection.\n");
        sb.Append("Request: ").Append(request.Trim());
        return sb.ToString();
    }

    private static string DescribeTypes(IReadOnlyList<BoardCommandItemState> items) =>
        string.Join(", ", items
            .GroupBy(i => i.Type)
            .OrderByDescending(g => g.Count())
            .Take(6)
            .Select(g => $"{g.Count()} {BoardCommandCatalog.DescribeItemType(g.Key, g.Count() != 1)}"));
}
