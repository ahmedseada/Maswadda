using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Ports;
using Maswadda.Application.Models;

namespace Maswadda.Application.CodeCheck;

/// <summary>Outcome of drafting: the updated packet and a line for the status bar.</summary>
public sealed record GoalDraftOutcome(CodeTaskPacket Packet, bool UsedModel, string Message);

/// <summary>
/// Drafts a packet's missing goal and acceptance criteria with a chat model, through the existing
/// <see cref="IAiTextAssistant"/> port (Idrak). Only missing or previously drafted fields are replaced; explicit or
/// user-edited ones are kept. Without a model nothing is drafted.
/// </summary>
/// <remarks>
/// WAVE2-MERGE: agent E1 is re-implementing <see cref="IAiTextAssistant"/> with tiers and a can-run check behind the same
/// port; when it exposes the tier, pass <see cref="AiModelTier.Tiny"/> here.
/// </remarks>
public sealed partial class CodeTaskGoalDrafter
{
    private readonly IAiTextAssistant? _textAssistant;

    public CodeTaskGoalDrafter(IAiTextAssistant? textAssistant = null)
    {
        _textAssistant = textAssistant;
    }

    /// <summary>True when the goal or the criteria may be (re)drafted.</summary>
    public static bool NeedsDraft(CodeTaskPacket packet) =>
        IsReplaceable(packet.GoalSource) || IsReplaceable(packet.CriteriaSource);

    /// <summary>Drafts with the tiny model (user-started, cancellable), or says why it could not.</summary>
    public async Task<GoalDraftOutcome> DraftWithModelAsync(CodeTaskPacket packet, CancellationToken ct = default, IProgress<string>? preview = null)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (!NeedsDraft(packet))
        {
            return new GoalDraftOutcome(packet, false, "The goal and criteria are already given; nothing to draft.");
        }

        if (_textAssistant is null)
        {
            return new GoalDraftOutcome(packet, false, "Nothing was drafted: the AI text assistant is not available.");
        }

        string context = BuildContext(packet);
        const string instruction =
            "Read this coding request. Write one line that starts with 'GOAL:' and states the goal in one short sentence. "
            + "Then write 2 to 4 lines that start with '- ', each a short, testable acceptance criterion. Write nothing else.";

        AiResult<string> reply = await _textAssistant.RewriteAsync(context, instruction, preview, ct).ConfigureAwait(false);
        if (!reply.IsSuccess)
        {
            ct.ThrowIfCancellationRequested();
            return new GoalDraftOutcome(packet, false, $"Nothing was drafted: {reply.Message ?? "the model returned nothing."}");
        }

        (string? goal, IReadOnlyList<string> criteria) = ParseDraft(reply.Value!);
        CodeTaskPacket result = packet;
        bool used = false;
        if (IsReplaceable(packet.GoalSource) && goal is not null)
        {
            result = result with { Goal = goal, GoalSource = PacketFieldSource.DraftedByModel };
            used = true;
        }

        if (IsReplaceable(packet.CriteriaSource) && criteria.Count > 0)
        {
            result = result with { AcceptanceCriteria = criteria, CriteriaSource = PacketFieldSource.DraftedByModel };
            used = true;
        }

        if (!used)
        {
            return new GoalDraftOutcome(packet, false, "Nothing was drafted: the model's reply did not follow the format.");
        }

        return new GoalDraftOutcome(result, true, "Goal and criteria drafted by the tiny model: check and edit them.");
    }

    /// <summary>Reads "GOAL: …" and "- criterion" lines from a model reply.</summary>
    public static (string? Goal, IReadOnlyList<string> Criteria) ParseDraft(string reply)
    {
        string text = CheckerOutputParser.Clean(reply);
        string? goal = null;
        var criteria = new List<string>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim().Trim('*').Trim();
            Match g = GoalLineRegex().Match(line);
            if (g.Success)
            {
                goal ??= g.Groups["text"].Value.Trim().Trim('*').Trim();
                continue;
            }

            Match c = CriterionLineRegex().Match(line);
            if (c.Success)
            {
                string item = LeadingMarkersRegex().Replace(c.Groups["text"].Value, string.Empty).Trim().Trim('*').Trim();
                if (item.Length > 3 && !item.StartsWith("GOAL", StringComparison.OrdinalIgnoreCase) && criteria.Count < 6)
                {
                    criteria.Add(item);
                }
            }
        }

        return (string.IsNullOrWhiteSpace(goal) ? null : goal, criteria.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    private static bool IsReplaceable(PacketFieldSource source) =>
        source is PacketFieldSource.Missing or PacketFieldSource.DraftedByModel;

    private static string BuildContext(CodeTaskPacket packet)
    {
        var b = new StringBuilder();
        if (packet.Notes.Length > 0)
        {
            b.AppendLine(packet.Notes.Length > 1500 ? packet.Notes[..1500] : packet.Notes);
        }

        foreach (ParsedError e in packet.Errors.Take(2))
        {
            b.Append("Error: ").AppendLine(e.Headline);
            if (e.TopUserFrame is { } f)
            {
                b.Append("At: ").AppendLine(f.Location);
            }
        }

        foreach (CodeSnippet s in packet.Snippets.Take(2))
        {
            string code = s.Code.Length > 1500 ? s.Code[..1500] : s.Code;
            b.Append("Code (").Append(s.Language).AppendLine("):").AppendLine(code);
        }

        if (packet.Constraints.Count > 0)
        {
            b.Append("Constraints: ").AppendLine(string.Join("; ", packet.Constraints));
        }

        return b.Length == 0 ? "(empty request)" : b.ToString();
    }

    [GeneratedRegex(@"^(?:#+\s*)?(?:GOAL|Goal|goal)\s*[:\-]\s*(?<text>.+)$")]
    private static partial Regex GoalLineRegex();

    [GeneratedRegex(@"^(?:[-*•]|\d+[.)]|\[ \])\s+(?<text>.+)$")]
    private static partial Regex CriterionLineRegex();

    [GeneratedRegex(@"^(?:\s*(?:[-*•]|\d+[.)]|\[ \])\s+)+")]
    private static partial Regex LeadingMarkersRegex();
}
