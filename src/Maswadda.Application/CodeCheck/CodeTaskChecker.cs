using Maswadda.Application.Ports;
using Maswadda.Application.Models;

namespace Maswadda.Application.CodeCheck;

/// <summary>
/// Runs the checker modes (Explain / Diagnose / Validate) over a <see cref="CodeTaskPacket"/>. It never modifies code. It
/// asks the local model through <see cref="ICodeCheckModelPort"/> (Idrak); without one there is no answer, only what is
/// missing.
/// </summary>
public sealed class CodeTaskChecker
{
    private const int SmallContext = 4096;

    private readonly ICodeCheckModelPort? _model;

    public CodeTaskChecker(ICodeCheckModelPort? model = null)
    {
        _model = model;
    }

    /// <summary>The tier's readiness, or a "not installed" report when no model port is registered.</summary>
    public AiModelReadiness CheckReadiness(AiModelTier tier, CodeModelPurpose purpose = CodeModelPurpose.Analyze) =>
        _model?.CheckReadiness(tier, purpose)
        ?? AiModelReadiness.Unavailable(tier, "The local AI layer (Idrak) is not installed.", "Install Maswadda with Idrak.");

    /// <summary>Runs <paramref name="mode"/> on <paramref name="packet"/> with <paramref name="tier"/>'s model; fails with what is missing when it cannot run.</summary>
    public async Task<AiResult<CheckerResult>> RunAsync(CodeTaskPacket packet, CheckerMode mode, AiModelTier tier, CancellationToken ct = default, IProgress<string>? preview = null)
    {
        ArgumentNullException.ThrowIfNull(packet);
        AiModelReadiness readiness = CheckReadiness(tier);
        if (_model is null || !readiness.CanRun)
        {
            return AiResult<CheckerResult>.Fail(readiness.StatusLine);
        }

        CheckerPrompt prompt = CheckerPromptBuilder.Build(packet, mode, readiness.ContextTokens);
        // Measured with RealModelValidateTests: without thinking Qwen3-1.7B caught 1 of 5 crashes, with it 5 of 5.
        AiResult<CodeModelReply> reply = await _model.GenerateAsync(
            new CodeModelRequest(tier, CodeModelPurpose.Analyze, prompt.SystemPrompt, prompt.UserPrompt, prompt.MaxTokens, 0.1f, Think: mode == CheckerMode.Validate) { Preview = preview },
            ct).ConfigureAwait(false);

        if (!reply.IsSuccess)
        {
            ct.ThrowIfCancellationRequested();
            return AiResult<CheckerResult>.Fail($"The model failed, so there is no answer: {reply.Message ?? "no reply"}");
        }

        CodeModelReply value = reply.Value!;
        CheckerResult result = Interpret(packet, mode, value.Text, value.ModelName, tier);
        return AiResult<CheckerResult>.Ok(result with { ConfidenceNote = ConfidenceNote(prompt, result) });
    }

    /// <summary>
    /// Explains an error from its text alone: the likely cause, then what to try. <paramref name="modelPath"/> is an installed
    /// model, or null for the one from Settings. Without a model it fails with what is missing.
    /// </summary>
    public async Task<AiResult<CodeModelReply>> ExplainErrorAsync(string text, bool inArabic, string? modelPath = null, CancellationToken ct = default, IProgress<string>? preview = null)
    {
        const AiModelTier Tier = AiModelTier.Tiny;
        AiModelReadiness readiness = CheckReadiness(Tier);
        if (_model is null || (!readiness.CanRun && modelPath is null))
        {
            return AiResult<CodeModelReply>.Fail(string.Join(' ', new[] { Capitalize(readiness.Message), readiness.Fix }.Where(s => !string.IsNullOrEmpty(s))));
        }

        CheckerPrompt prompt = CheckerPromptBuilder.BuildErrorText(text, inArabic, readiness.CanRun ? readiness.ContextTokens : SmallContext);
        AiResult<CodeModelReply> reply = await _model.GenerateAsync(
            new CodeModelRequest(Tier, CodeModelPurpose.Analyze, prompt.SystemPrompt, prompt.UserPrompt, prompt.MaxTokens) { Preview = preview, ModelPath = modelPath },
            ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return reply.IsSuccess ? AiResult<CodeModelReply>.Ok(reply.Value! with { Text = CheckerOutputParser.Clean(reply.Value.Text) }) : reply;
    }

    /// <summary>Turns a model reply into a result. Everything in it comes from the reply.</summary>
    public static CheckerResult Interpret(CodeTaskPacket packet, CheckerMode mode, string reply, string modelName, AiModelTier tier)
    {
        ArgumentNullException.ThrowIfNull(packet);
        IReadOnlyList<string> criteria = CheckerPromptBuilder.CriteriaForValidation(packet);
        ParsedCheckerOutput parsed = CheckerOutputParser.Parse(mode, reply, criteria);
        string engine = $"Local model {modelName}";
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

            string headline = $"{CheckerText.Glyph(overall)} {Capitalize(CheckerText.Label(overall))}: "
                              + $"{parsed.Criteria.Count(c => c.Verdict == CheckVerdict.Satisfied)} of {parsed.Criteria.Count} criteria met";
            return new CheckerResult(mode, headline, overall, sections, parsed.Criteria,
                parsed.Criteria.SelectMany(c => c.Lines).Concat(parsed.LineRefs).Distinct().ToList(),
                modelName, tier, engine, null, clean);
        }

        var merged = parsed.Sections.ToList();
        if (merged.Count == 0)
        {
            merged.Add(new CheckerSection("Summary", SplitLines(clean, 20)));
        }

        string headingOfHeadline = mode == CheckerMode.Diagnose ? "Cause" : "Summary";
        string first = (merged.FirstOrDefault(s => s.Heading == headingOfHeadline) ?? merged[0]).Items.FirstOrDefault() ?? CheckerText.ModeLabel(mode);
        string resultHeadline = first.Length > 120 ? first[..120] + "…" : first;

        if (!parsed.FollowedFormat && merged.All(s => s.Heading == "Summary"))
        {
            engine += " · reply did not follow the requested headings";
        }

        string[] order = mode == CheckerMode.Explain
            ? ["Summary", "Steps", "Inputs", "Outputs", "Side effects"]
            : ["Cause", "Evidence", "Suggested fixes"];
        merged = merged.OrderBy(s => Array.IndexOf(order, s.Heading) is int i and >= 0 ? i : order.Length).ToList();
        return new CheckerResult(mode, resultHeadline, null, merged, [], parsed.LineRefs, modelName, tier, engine, null, clean);
    }

    /// <summary>A note on trimmed input or format problems, or null.</summary>
    public static string? ConfidenceNote(CheckerPrompt prompt, CheckerResult result)
    {
        var notes = new List<string>();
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
