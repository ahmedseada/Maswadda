using Maswadda.Application.Ports;
using Maswadda.Application.Models;

namespace Maswadda.Application.CodeCheck;

/// <summary>
/// Runs the checker modes (Explain / Diagnose / Validate) over a <see cref="CodeTaskPacket"/>. It never modifies code. It
/// uses the tier's local model when it can run and falls back to <see cref="RuleBasedChecker"/> (clearly labelled) when it
/// can't, and always adds an honest confidence note for tiny models on large packets.
/// </summary>
public sealed class CodeTaskChecker
{
    /// <summary>Above this many estimated tokens a tiny model's answer is flagged as low confidence.</summary>
    public const int TinyComfortTokens = 1500;

    private readonly ICodeCheckModelPort? _model;

    public CodeTaskChecker(ICodeCheckModelPort? model = null)
    {
        _model = model;
    }

    /// <summary>The tier's readiness, or a "not installed" report when no model port is registered.</summary>
    public AiModelReadiness CheckReadiness(AiModelTier tier, CodeModelPurpose purpose = CodeModelPurpose.Analyze) =>
        _model?.CheckReadiness(tier, purpose)
        ?? AiModelReadiness.Unavailable(tier, "The local AI layer (Idrak) is not installed.", "Use the rule-based checks, or install Maswadda with Idrak.");

    /// <summary>The tier the Checker suggests for <paramref name="packet"/>: Standard for multi-file validation when it can run.</summary>
    public AiModelTier SuggestTier(CodeTaskPacket packet, CheckerMode mode)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (mode == CheckerMode.Validate && packet.IsMultiFile && CheckReadiness(AiModelTier.Standard).CanRun)
        {
            return AiModelTier.Standard;
        }

        return AiModelTier.Tiny;
    }

    /// <summary>Runs <paramref name="mode"/> on <paramref name="packet"/> with <paramref name="tier"/>'s model (or rules).</summary>
    public async Task<CheckerResult> RunAsync(CodeTaskPacket packet, CheckerMode mode, AiModelTier tier, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(packet);
        AiModelReadiness readiness = CheckReadiness(tier);
        if (_model is null || !readiness.CanRun)
        {
            return RuleBasedChecker.Check(packet, mode, tier, $"Rule-based (no model): {readiness.StatusLine}");
        }

        CheckerPrompt prompt = CheckerPromptBuilder.Build(packet, mode, readiness.ContextTokens);
        AiResult<CodeModelReply> reply = await _model.GenerateAsync(
            new CodeModelRequest(tier, CodeModelPurpose.Analyze, prompt.SystemPrompt, prompt.UserPrompt, prompt.MaxTokens, 0.1f),
            ct).ConfigureAwait(false);

        if (!reply.IsSuccess)
        {
            ct.ThrowIfCancellationRequested();
            return RuleBasedChecker.Check(packet, mode, tier, $"Rule-based (the model failed: {reply.Message ?? "no reply"})");
        }

        CodeModelReply value = reply.Value!;
        CheckerResult result = Interpret(packet, mode, value.Text, value.ModelName, tier);
        return result with { ConfidenceNote = ConfidenceNote(packet, tier, value.ModelName, prompt, result) };
    }

    /// <summary>Turns a model reply into a result, merging in rule-based evidence so file:line references are never lost.</summary>
    public static CheckerResult Interpret(CodeTaskPacket packet, CheckerMode mode, string reply, string modelName, AiModelTier tier)
    {
        ArgumentNullException.ThrowIfNull(packet);
        IReadOnlyList<string> criteria = CheckerPromptBuilder.CriteriaForValidation(packet);
        ParsedCheckerOutput parsed = CheckerOutputParser.Parse(mode, reply, criteria);
        string engine = $"Local model {modelName} ({AiModelReadiness.TierLabel(tier)})";
        string clean = CheckerOutputParser.Clean(reply);

        if (mode == CheckerMode.Validate)
        {
            CheckVerdict overall = CheckerText.Combine(parsed.Criteria);
            var sections = new List<CheckerSection>();
            if (!parsed.FollowedFormat)
            {
                sections.Add(new CheckerSection("Model reply (format not followed)", SplitLines(clean, 12)));
            }
            else if (parsed.ModelOverall is CheckVerdict said && said != overall)
            {
                sections.Add(new CheckerSection("Note", [$"The model's overall answer ({CheckerText.Label(said)}) disagrees with its per-criterion verdicts; the verdicts win."]));
            }

            if (packet.Errors.Count > 0 && overall == CheckVerdict.Satisfied)
            {
                overall = CheckVerdict.Unsure;
                sections.Add(new CheckerSection("Note", [$"The input contains an error ({packet.Errors[0].Headline}), so the task is not proven satisfied."]));
            }

            string headline = $"{CheckerText.Glyph(overall)} {Capitalize(CheckerText.Label(overall))}: "
                              + $"{parsed.Criteria.Count(c => c.Verdict == CheckVerdict.Satisfied)} of {parsed.Criteria.Count} criteria met";
            return new CheckerResult(mode, headline, overall, sections, parsed.Criteria,
                parsed.Criteria.SelectMany(c => c.Lines).Concat(parsed.LineRefs).Distinct().ToList(),
                true, modelName, tier, engine, null, clean);
        }

        var merged = parsed.Sections.ToList();
        if (merged.Count == 0)
        {
            merged.Add(new CheckerSection("Summary", SplitLines(clean, 20)));
        }

        var evidence = parsed.LineRefs.ToList();
        string resultHeadline;
        if (mode == CheckerMode.Diagnose)
        {
            // Keep the parser-found failing line as evidence even when the model forgot to cite it.
            CheckerResult rules = RuleBasedChecker.Check(packet, CheckerMode.Diagnose, tier, string.Empty);
            foreach (CodeLineRef r in rules.Evidence.Where(r => !evidence.Contains(r)))
            {
                evidence.Insert(0, r);
            }

            // The stack-trace facts (failing line and its code, callers) always come first; the model's claims follow.
            IReadOnlyList<string> ruleEvidence = packet.Errors.Count > 0 ? rules.SectionItems("Evidence") : [];
            int evidenceIndex = merged.FindIndex(s => s.Heading == "Evidence");
            if (evidenceIndex < 0 && ruleEvidence.Count > 0)
            {
                int causeIndex = merged.FindIndex(s => s.Heading == "Cause");
                merged.Insert(causeIndex < 0 ? 0 : causeIndex + 1, new CheckerSection("Evidence", ruleEvidence));
            }
            else if (evidenceIndex >= 0 && ruleEvidence.Count > 0)
            {
                List<string> modelItems = merged[evidenceIndex].Items.Where(i => !ruleEvidence.Contains(i, StringComparer.Ordinal)).ToList();
                merged[evidenceIndex] = merged[evidenceIndex] with { Items = ruleEvidence.Concat(modelItems.Select(i => "Model: " + i)).ToList() };
            }

            resultHeadline = packet.Errors.Count == 0 ? "Possible problems (no error message was given)" : rules.Headline;
        }
        else
        {
            string summary = merged.FirstOrDefault(s => s.Heading == "Summary")?.Items.FirstOrDefault() ?? "Explanation";
            resultHeadline = summary.Length > 120 ? summary[..120] + "…" : summary;
        }

        if (!parsed.FollowedFormat && merged.All(s => s.Heading == "Summary"))
        {
            engine += " · reply did not follow the requested headings";
        }

        string[] order = mode == CheckerMode.Explain
            ? ["Summary", "Steps", "Inputs", "Outputs", "Side effects"]
            : ["Cause", "Evidence", "Suggested fixes"];
        merged = merged.OrderBy(s => Array.IndexOf(order, s.Heading) is int i and >= 0 ? i : order.Length).ToList();
        return new CheckerResult(mode, resultHeadline, null, merged, [], evidence, true, modelName, tier, engine, null, clean);
    }

    /// <summary>Honest confidence note: tiny model + large packet, trimmed input, or format problems.</summary>
    public static string? ConfidenceNote(CodeTaskPacket packet, AiModelTier tier, string modelName, CheckerPrompt prompt, CheckerResult result)
    {
        ArgumentNullException.ThrowIfNull(packet);
        var notes = new List<string>();
        if (tier == AiModelTier.Tiny && (packet.EstimatedTokens > TinyComfortTokens || packet.IsMultiFile))
        {
            string size = packet.IsMultiFile
                ? $"spans {packet.CodeSourceCount} code sources (~{packet.EstimatedTokens:N0} tokens)"
                : $"is large (~{packet.EstimatedTokens:N0} tokens)";
            notes.Add($"Low confidence: {modelName} is a tiny model and this packet {size}. "
                      + "Treat the answer as a hint; for multi-file validation switch to the Standard tier, or use the Claude Code prompt.");
        }
        else if (tier == AiModelTier.Tiny)
        {
            notes.Add($"{modelName} is a tiny local model: good for a quick read, but verify its claims against the code.");
        }

        if (prompt.Trimmed)
        {
            notes.Add($"About {prompt.OmittedChars:N0} characters of code were left out to fit the model's context.");
        }

        if (result.Mode == CheckerMode.Validate && result.Criteria.Count(c => c.Reason.StartsWith("The model gave no verdict", StringComparison.Ordinal)) is int missing and > 0)
        {
            notes.Add($"The model skipped {missing} criterion(s); they are marked ⚠ unsure.");
        }

        return notes.Count == 0 ? null : string.Join(" ", notes);
    }

    private static IReadOnlyList<string> SplitLines(string text, int max) =>
        text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(max).ToList();

    private static string Capitalize(string value) => value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];
}
