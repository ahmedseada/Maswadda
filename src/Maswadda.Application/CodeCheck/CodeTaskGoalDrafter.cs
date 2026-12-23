using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Ports;
using Maswadda.Application.Models;

namespace Maswadda.Application.CodeCheck;

/// <summary>Outcome of drafting: the updated packet and a line for the status bar.</summary>
public sealed record GoalDraftOutcome(CodeTaskPacket Packet, bool UsedModel, string Message);

/// <summary>
/// Fills a packet's missing goal and acceptance criteria. <see cref="DraftWithRules"/> is instant and model-free;
/// <see cref="DraftWithModelAsync"/> asks the tiny model through the existing <see cref="IAiTextAssistant"/> port and falls
/// back to the rules. Only missing (or previously drafted) fields are replaced; explicit or user-edited ones are kept.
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

    /// <summary>
    /// Model-free draft from the error, the code and the notes. Replaces missing or drafted fields, or only missing ones
    /// when <paramref name="onlyMissing"/> is true; explicit and user-edited fields are never touched.
    /// </summary>
    public static CodeTaskPacket DraftWithRules(CodeTaskPacket packet, bool onlyMissing = false)
    {
        ArgumentNullException.ThrowIfNull(packet);
        bool Replace(PacketFieldSource source) => onlyMissing ? source == PacketFieldSource.Missing : IsReplaceable(source);

        CodeTaskPacket result = packet;
        if (Replace(packet.GoalSource) && RuleGoal(packet) is { } goal)
        {
            result = result with { Goal = goal, GoalSource = PacketFieldSource.DraftedByRules };
        }

        if (Replace(packet.CriteriaSource))
        {
            IReadOnlyList<string> criteria = RuleCriteria(result);
            if (criteria.Count > 0)
            {
                result = result with { AcceptanceCriteria = criteria, CriteriaSource = PacketFieldSource.DraftedByRules };
            }
        }

        return result;
    }

    /// <summary>Drafts with the tiny model (user-started, cancellable); falls back to the rules with the reason.</summary>
    public async Task<GoalDraftOutcome> DraftWithModelAsync(CodeTaskPacket packet, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (!NeedsDraft(packet))
        {
            return new GoalDraftOutcome(packet, false, "The goal and criteria are already given; nothing to draft.");
        }

        if (_textAssistant is null)
        {
            return new GoalDraftOutcome(DraftWithRules(packet), false, "Drafted by rules: the AI text assistant is not available.");
        }

        string context = BuildContext(packet);
        const string instruction =
            "Read this coding request. Write one line that starts with 'GOAL:' and states the goal in one short sentence. "
            + "Then write 2 to 4 lines that start with '- ', each a short, testable acceptance criterion. Write nothing else.";

        AiResult<string> reply = await _textAssistant.RewriteAsync(context, instruction, ct).ConfigureAwait(false);
        if (!reply.IsSuccess)
        {
            ct.ThrowIfCancellationRequested();
            return new GoalDraftOutcome(DraftWithRules(packet), false, $"Drafted by rules: {reply.Message ?? "the model returned nothing"}.");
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
            return new GoalDraftOutcome(DraftWithRules(packet), false, "Drafted by rules: the model's reply did not follow the format.");
        }

        // Fill whatever the model left out with rules.
        result = DraftWithRules(result, onlyMissing: true);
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
        source is PacketFieldSource.Missing or PacketFieldSource.DraftedByRules or PacketFieldSource.DraftedByModel;

    private static string? RuleGoal(CodeTaskPacket packet)
    {
        if (packet.Errors.Count > 0)
        {
            ParsedError e = packet.Errors[0];
            StackFrameRef? top = e.TopUserFrame;
            string where = top?.Line is not null ? $" at {packet.DisplayLocationFor(top)}" : string.Empty;
            return e.Kind == ParsedErrorKind.CompileError
                ? $"Fix the build error {e.Code ?? string.Empty}{where}: {e.Message}".Replace("  ", " ", StringComparison.Ordinal)
                : $"Find and fix the cause of {e.ErrorType ?? "the error"}{where}.";
        }

        string firstSentence = FirstSentence(packet.Notes);
        if (firstSentence.Length > 0)
        {
            return firstSentence;
        }

        if (packet.HasCode)
        {
            string language = packet.Snippets.FirstOrDefault()?.Language ?? packet.Files.FirstOrDefault(f => f.IsResolved)?.Language ?? "code";
            return $"Understand what this {language} code does and check it for problems.";
        }

        return null;
    }

    private static IReadOnlyList<string> RuleCriteria(CodeTaskPacket packet)
    {
        var criteria = new List<string>();
        if (packet.Errors.Count > 0)
        {
            ParsedError e = packet.Errors[0];
            criteria.Add(e.Kind == ParsedErrorKind.CompileError
                ? $"The build succeeds without {e.Code ?? "this error"}."
                : $"{e.ErrorType ?? "The error"} no longer occurs for the same input.");
            criteria.Add("Existing behaviour and tests keep working.");
        }
        else if (!string.IsNullOrWhiteSpace(packet.Goal))
        {
            criteria.Add($"The code does what the goal says: {packet.Goal.TrimEnd('.')}.");
            criteria.Add("It compiles/parses without errors.");
        }

        return criteria;
    }

    private static string FirstSentence(string notes)
    {
        string text = notes.Replace('\n', ' ').Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        Match m = SentenceRegex().Match(text);
        string sentence = (m.Success ? m.Value : text).Trim();
        return sentence.Length > 200 ? sentence[..200] + "…" : sentence;
    }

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

    [GeneratedRegex(@"^.+?[.!?](?=\s|$)")]
    private static partial Regex SentenceRegex();
}
