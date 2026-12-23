using Maswadda.Application.CodeCheck;
using Maswadda.Infrastructure.CodeCheck;
using Xunit;
using Maswadda.Application.Models;

namespace Maswadda.Tests.CodeCheck;

[Trait("Category", "CodeCheck")]
public sealed class CheckerTests : IDisposable
{
    private readonly SampleRepo _repo = new();
    private readonly CodeTaskPacketBuilder _builder = new(new LinkedFolderFileReader());

    public void Dispose() => _repo.Dispose();

    private CodeTaskPacket TracePacket(string? extra = null) =>
        _builder.Build(new CodeTaskBuildRequest([new CodeTaskSource(CodeTaskSourceKind.Text, SampleRepo.Trace + (extra ?? string.Empty))], [_repo.Root]));

    // ---------- Verdict parsing ----------

    [Fact]
    public void ParseValidation_ReadsPassFailUnsureAndLineRefs()
    {
        const string reply = """
            <think>
            Let me check.
            </think>
            C1: PASS - returns an error result when the customer is missing (L12-14)
            C2: ✖ the receipt is no longer built for known customers, see src/Shop/Orders/OrderService.cs:15
            C3: UNSURE - no test covers it
            OVERALL: FAIL
            """;

        ParsedCheckerOutput parsed = CheckerOutputParser.Parse(CheckerMode.Validate, reply, ["a", "b", "c"]);

        Assert.True(parsed.FollowedFormat);
        Assert.Equal([CheckVerdict.Satisfied, CheckVerdict.NotSatisfied, CheckVerdict.Unsure], parsed.Criteria.Select(c => c.Verdict).ToArray());
        Assert.Equal(new CodeLineRef(null, 12, 14), parsed.Criteria[0].Lines[0]);
        Assert.Equal(new CodeLineRef("src/Shop/Orders/OrderService.cs", 15), parsed.Criteria[1].Lines[0]);
        Assert.Equal(CheckVerdict.NotSatisfied, parsed.ModelOverall);
        Assert.Equal(CheckVerdict.NotSatisfied, CheckerText.Combine(parsed.Criteria));
    }

    [Fact]
    public void ParseValidation_LooseLinesAndMissingCriteria_AreHandledHonestly()
    {
        const string reply = """
            Here is my review:
            **C1**: The handler returns 404 for unknown ids - PASSED
            2. yes - it trims input
            """;

        ParsedCheckerOutput parsed = CheckerOutputParser.Parse(CheckerMode.Validate, reply, ["returns 404", "trims input", "logs the error"]);

        Assert.Equal(CheckVerdict.Satisfied, parsed.Criteria[0].Verdict);
        Assert.Equal(CheckVerdict.Satisfied, parsed.Criteria[1].Verdict);
        Assert.Equal(CheckVerdict.Unsure, parsed.Criteria[2].Verdict);
        Assert.StartsWith("The model gave no verdict", parsed.Criteria[2].Reason);
        Assert.Equal(CheckVerdict.Unsure, CheckerText.Combine(parsed.Criteria));
    }

    [Theory]
    [InlineData("PASS", CheckVerdict.Satisfied)]
    [InlineData("✔", CheckVerdict.Satisfied)]
    [InlineData("not satisfied", CheckVerdict.NotSatisfied)]
    [InlineData("❌", CheckVerdict.NotSatisfied)]
    [InlineData("partial", CheckVerdict.Unsure)]
    [InlineData("banana", null)]
    public void MapVerdict_KnowsCommonWordsAndGlyphs(string word, CheckVerdict? expected) =>
        Assert.Equal(expected, CheckerOutputParser.MapVerdict(word));

    [Fact]
    public void ParseExplain_ReadsHeadingsAndStripsListMarkers()
    {
        const string reply = """
            **SUMMARY:** Submits an order and builds a receipt.
            STEPS:
            1. Looks up the customer (L12)
            2. Reads the customer's name (L14)
            INPUTS: an Order
            OUTPUTS: a Receipt
            SIDE EFFECTS: none
            """;

        ParsedCheckerOutput parsed = CheckerOutputParser.Parse(CheckerMode.Explain, reply, []);

        Assert.True(parsed.FollowedFormat);
        Assert.Equal(["Summary", "Steps", "Inputs", "Outputs", "Side effects"], parsed.Sections.Select(s => s.Heading).ToArray());
        Assert.Equal("Looks up the customer (L12)", parsed.Sections[1].Items[0]);
        Assert.Contains(new CodeLineRef(null, 14), parsed.LineRefs);
    }

    // ---------- Checker with a model ----------

    [Fact]
    public async Task Validate_WithModel_ProducesVerdictsAndTinyModelConfidenceNote()
    {
        CodeTaskPacket packet = TracePacket("\nAcceptance criteria:\n- Unknown customers get a clear error\n- Known customers get a receipt");
        var model = new FakeCodeModel("C1: FAIL - customer.Name is dereferenced without a null check (L14)\nC2: PASS - receipt built at L15\nOVERALL: FAIL");

        CheckerResult result = await new CodeTaskChecker(model).RunAsync(packet, CheckerMode.Validate, AiModelTier.Tiny);

        Assert.True(result.UsedModel);
        Assert.Equal(CheckVerdict.NotSatisfied, result.Verdict);
        Assert.Equal(2, result.Criteria.Count);
        Assert.StartsWith("✖ Not satisfied: 1 of 2 criteria met", result.Headline);
        Assert.NotNull(result.ConfidenceNote);
        Assert.Contains("tiny", result.ConfidenceNote, StringComparison.OrdinalIgnoreCase);
        CodeModelRequest request = Assert.Single(model.Requests);
        Assert.Contains("C1. Unknown customers get a clear error", request.UserPrompt);
        Assert.Contains(">>14| ", request.UserPrompt);
        Assert.Contains("FILE src/Shop/Orders/OrderService.cs", request.UserPrompt);
    }

    [Fact]
    public async Task Validate_AllPassButErrorPresent_IsDowngradedToUnsure()
    {
        CodeTaskPacket packet = TracePacket("\nAcceptance criteria:\n- Works");
        var model = new FakeCodeModel("C1: PASS - fine\nOVERALL: PASS");

        CheckerResult result = await new CodeTaskChecker(model).RunAsync(packet, CheckerMode.Validate, AiModelTier.Tiny);

        Assert.Equal(CheckVerdict.Unsure, result.Verdict);
    }

    [Fact]
    public async Task Diagnose_WithModelThatForgetsEvidence_KeepsParserEvidence()
    {
        CodeTaskPacket packet = TracePacket();
        var model = new FakeCodeModel("CAUSE: The customer can be null.\nFIXES:\n1. Check for null before reading Name.");

        CheckerResult result = await new CodeTaskChecker(model).RunAsync(packet, CheckerMode.Diagnose, AiModelTier.Tiny);

        Assert.True(result.UsedModel);
        Assert.Contains(new CodeLineRef("src/Shop/Orders/OrderService.cs", 14), result.Evidence);
        Assert.Contains(result.SectionItems("Evidence"), e => e.Contains("src/Shop/Orders/OrderService.cs:14", StringComparison.Ordinal));
        Assert.Equal(["Check for null before reading Name."], result.SectionItems("Suggested fixes"));
    }

    [Fact]
    public async Task Diagnose_WithModelEvidence_KeepsStackTraceFactsFirst()
    {
        CodeTaskPacket packet = TracePacket();
        var model = new FakeCodeModel("CAUSE: order is null.\nEVIDENCE: line 12 - the order is read here\nFIXES:\n1. Check order.");

        CheckerResult result = await new CodeTaskChecker(model).RunAsync(packet, CheckerMode.Diagnose, AiModelTier.Tiny);

        IReadOnlyList<string> evidence = result.SectionItems("Evidence");
        Assert.StartsWith("src/Shop/Orders/OrderService.cs:14 - fails here", evidence[0]);
        Assert.Contains("Model: line 12 - the order is read here", evidence);
    }

    // ---------- No-model fallbacks ----------

    [Fact]
    public async Task NoModel_Diagnose_UsesKnowledgeBaseAndFailingLine()
    {
        CodeTaskPacket packet = TracePacket();

        CheckerResult result = await new CodeTaskChecker(new FakeCodeModel("", canRun: false)).RunAsync(packet, CheckerMode.Diagnose, AiModelTier.Tiny);

        Assert.False(result.UsedModel);
        Assert.StartsWith("Rule-based (no model): ✖ Can't run", result.EngineNote);
        Assert.Contains("null", result.SectionItems("Cause")[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains(result.SectionItems("Evidence"), e => e.Contains("fails here: `string name = customer.Name.Trim();`", StringComparison.Ordinal));
        Assert.Contains(result.SectionItems("Evidence"), e => e.Contains("`customer`", StringComparison.Ordinal));
        Assert.Equal("System.NullReferenceException at src/Shop/Orders/OrderService.cs:14", result.Headline);
    }

    [Fact]
    public async Task NoModel_Validate_IsUnsureForEveryCriterion()
    {
        CodeTaskPacket packet = TracePacket("\nAcceptance criteria:\n- Receipt contains the customer name\n- Sends an email");

        CheckerResult result = await new CodeTaskChecker().RunAsync(packet, CheckerMode.Validate, AiModelTier.Tiny);

        Assert.Equal(CheckVerdict.Unsure, result.Verdict);
        Assert.All(result.Criteria, c => Assert.Equal(CheckVerdict.Unsure, c.Verdict));
        Assert.Contains("related code at", result.Criteria[0].Reason);
        Assert.Contains("no code mentions", result.Criteria[1].Reason);
    }

    [Fact]
    public async Task NoModel_Explain_OutlinesFunctionsInputsOutputsAndSideEffects()
    {
        const string code = """
            public static int Count(string path)
            {
                var lines = File.ReadAllLines(path);
                Console.WriteLine(lines.Length);
                return lines.Length;
            }
            """;
        CodeTaskPacket packet = _builder.Build(new CodeTaskBuildRequest([new CodeTaskSource(CodeTaskSourceKind.Code, code, "Counter", "csharp")], []));

        CheckerResult result = await new CodeTaskChecker().RunAsync(packet, CheckerMode.Explain, AiModelTier.Tiny);

        Assert.Contains(result.SectionItems("Steps"), s => s.Contains("defines `Count(string path)` (L1)", StringComparison.Ordinal));
        Assert.Contains(result.SectionItems("Outputs"), s => s.Contains("returns `lines.Length` (L5)", StringComparison.Ordinal));
        Assert.Contains(result.SectionItems("Side effects"), s => s.StartsWith("Reads or writes files (L3", StringComparison.Ordinal));
        Assert.Contains(result.SectionItems("Side effects"), s => s.StartsWith("Uses the console (L4", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("KeyError", "'price'", "dictionary")]
    [InlineData("TypeError", "Cannot read properties of undefined (reading 'name')", "null")]
    [InlineData("panic: unwrap on None", "called `Option::unwrap()` on a `None` value", "Option::unwrap()")]
    [InlineData("java.lang.ArrayIndexOutOfBoundsException", "Index 5 out of bounds for length 3", "index")]
    public void KnowledgeBase_CoversEachLanguage(string type, string message, string expected)
    {
        var error = new ParsedError(TraceLanguage.Unknown, ParsedErrorKind.Exception, type, message, null, []);

        Assert.Contains(expected, RuleBasedChecker.LookUp(error)!.Value.Cause, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ResultMarkdown_HasTitleVerdictsAndEngine()
    {
        var result = new CheckerResult(CheckerMode.Validate, "✖ Not satisfied: 0 of 1 criteria met", CheckVerdict.NotSatisfied, [],
            [new CriterionVerdict(1, "Handles unknown customers", CheckVerdict.NotSatisfied, "no null check (L14)", [new CodeLineRef(null, 14)])],
            [], true, "Qwen3-0.6B", AiModelTier.Tiny, "Local model Qwen3-0.6B (Tiny tier)", "Low confidence", null);

        string md = CodeTaskMarkdown.RenderResultMarkdown(result);

        Assert.StartsWith("## ✖ Validate: Not satisfied: 0 of 1 criteria met", md);
        Assert.Contains("- ✖ **Handles unknown customers** — no null check (L14)", md);
        Assert.Contains("_Local model Qwen3-0.6B (Tiny tier)_", md);
        Assert.Contains("> ⚠ Low confidence", md);
    }

    [Fact]
    public async Task Explain_PromptHasOnlyCode_AndSectionsAreOrdered()
    {
        CodeTaskPacket packet = TracePacket("\nGoal: Make Submit safe\nAcceptance criteria:\n- No crash");
        var model = new FakeCodeModel("SIDE EFFECTS: none\nINPUTS: an order\nSUMMARY: Builds a receipt.\nSTEPS:\n1. Finds the customer (L12)");

        CheckerResult result = await new CodeTaskChecker(model).RunAsync(packet, CheckerMode.Explain, AiModelTier.Tiny);

        string prompt = Assert.Single(model.Requests).UserPrompt;
        Assert.DoesNotContain("TASK:", prompt);
        Assert.DoesNotContain("Make Submit safe", prompt);
        Assert.Contains("FILE src/Shop/Orders/OrderService.cs", prompt);
        Assert.Equal(["Summary", "Steps", "Inputs", "Side effects"], result.Sections.Select(s => s.Heading).ToArray());
    }

    [Fact]
    public void PromptBuilder_TrimsLargePacketsToTheBudget()
    {
        string bigCode = string.Join('\n', Enumerable.Range(1, 3000).Select(i => $"int value{i} = {i};"));
        CodeTaskPacket packet = _builder.Build(new CodeTaskBuildRequest([new CodeTaskSource(CodeTaskSourceKind.Code, bigCode, "Big", "csharp")], []));

        CheckerPrompt prompt = CheckerPromptBuilder.Build(packet, CheckerMode.Explain, contextTokens: 4096);

        Assert.True(prompt.Trimmed);
        Assert.True(prompt.UserPrompt.Length < 12_000);
        Assert.Contains("[trimmed]", prompt.UserPrompt);
    }
}
