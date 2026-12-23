using Maswadda.Ai.Idrak;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Validation;
using Maswadda.Infrastructure.CodeCheck;
using Xunit;
using Maswadda.Application.Models;

namespace Maswadda.Tests.CodeCheck;

[Trait("Category", "CodeCheck")]
public sealed class SnippetAndExecutorTests
{
    private readonly SnippetSyntaxChecker _syntax = new(new IdrakCodeSyntaxVerifier());

    // ---------- Snippet syntax check ----------

    [Fact]
    public void CSharp_UsesRoslynVerifier()
    {
        Assert.True(_syntax.Check("public int Add(int a, int b) => a + b;", "cs").IsValid);
        SnippetSyntaxResult bad = _syntax.Check("public int Add(int a, int b) { return a + ; }", "csharp");
        Assert.False(bad.IsValid);
        Assert.StartsWith("✖", bad.Summary);
    }

    [Fact]
    public void Json_StrictParseWithLine()
    {
        Assert.True(_syntax.Check("{\"a\": [1, 2]}", "json").IsValid);
        SnippetSyntaxResult bad = _syntax.Check("{\n  \"a\": 1,\n  \"b\": \n}", "json");
        Assert.False(bad.IsValid);
        Assert.Equal(4, bad.Diagnostics[0].Line);
    }

    [Fact]
    public void Yaml_LightCheck()
    {
        const string good = """
            name: build
            on:
              push:
                branches: [main]
            jobs:
              test:
                runs-on: ubuntu-latest
                steps:
                  - run: |
                      echo "it's fine"
                        indented: inside a block scalar
                  - name: don't worry
            """;
        Assert.True(_syntax.Check(good, "yml").IsValid, _syntax.Check(good, "yml").Summary);

        Assert.Contains(_syntax.Check("a:\n\tb: 1", "yaml").Diagnostics, d => d.Id == "YAML001");
        Assert.Contains(_syntax.Check("a:\n    b: 1\n  c: 2", "yaml").Diagnostics, d => d.Id == "YAML002");
        Assert.Contains(_syntax.Check("a: \"open", "yaml").Diagnostics, d => d.Id == "YAML003");
        Assert.Contains(_syntax.Check("a: [1, 2", "yaml").Diagnostics, d => d.Id == "YAML004");
    }

    [Fact]
    public void Python_LightCheck()
    {
        const string good = """"
            import re

            def total(items: list[dict]) -> float:
                """Sum prices.
                Multi-line docstring."""
                match = re.match(r"\d+", "12")
                if not items: return 0.0
                result = sum(
                    i["price"] for i in items
                )
                return result
            """";
        Assert.True(_syntax.Check(good, "py").IsValid, _syntax.Check(good, "py").Summary);

        Assert.Contains(_syntax.Check("def f(x)\n    return x", "python").Diagnostics, d => d.Id == "PY007");
        Assert.Contains(_syntax.Check("if x:\nprint(x)", "python").Diagnostics, d => d.Id == "PY001");
        Assert.Contains(_syntax.Check("x = 1\n    y = 2", "python").Diagnostics, d => d.Id == "PY002");
        Assert.Contains(_syntax.Check("def f():\n        a = 1\n    b = 2", "python").Diagnostics, d => d.Id == "PY003");
        Assert.Contains(_syntax.Check("print((1, 2)", "python").Diagnostics, d => d.Id == "PY009");
        Assert.Contains(_syntax.Check("s = 'open", "python").Diagnostics, d => d.Id == "PY004");
    }

    [Fact]
    public void JavaScript_LightCheck()
    {
        const string good = """
            // comment with ) and {
            const re = /[)}\]]+/g;
            const msg = `total: ${items.map(i => i.price).join(", ")}`;
            function f(a) { return a / 2; /* (unbalanced in comment */ }
            """;
        Assert.True(_syntax.Check(good, "js").IsValid, _syntax.Check(good, "js").Summary);

        SnippetSyntaxResult bad = _syntax.Check("function f(a) {\n  if (a) {\n    return a;\n}\n", "ts");
        Assert.False(bad.IsValid);
        Assert.Contains(bad.Diagnostics, d => d.Id == "SYN006" && d.Line == 1);
        Assert.Contains(_syntax.Check("const a = [1, 2);", "javascript").Diagnostics, d => d.Id == "SYN005");
    }

    [Fact]
    public void UnknownLanguage_IsReportedAsNotChecked()
    {
        SnippetSyntaxResult r = _syntax.Check("SELECT 1", "sql");

        Assert.False(r.IsSupported);
        Assert.Contains("not checked", r.Summary);
    }

    // ---------- Diff ----------

    [Fact]
    public void TextDiff_UnifiedDiffShowsHunk()
    {
        string diff = TextDiff.Unified("a\nb\nc\nd\n", "a\nB\nc\nd\ne\n", "a/x.cs", "b/x.cs");

        Assert.Contains("--- a/x.cs", diff);
        Assert.Contains("+++ b/x.cs", diff);
        Assert.Contains("@@ -1,4 +1,5 @@", diff);
        Assert.Contains("-b", diff);
        Assert.Contains("+B", diff);
        Assert.Contains("+e", diff);
        Assert.Equal(string.Empty, TextDiff.Unified("same", "same"));
    }

    [Fact]
    public void TextDiff_ComputeKeepsLineNumbers()
    {
        IReadOnlyList<DiffLine> lines = TextDiff.Compute("one\ntwo\nthree", "one\n2\nthree");

        Assert.Equal([DiffLineKind.Context, DiffLineKind.Removed, DiffLineKind.Added, DiffLineKind.Context], lines.Select(l => l.Kind).ToArray());
        Assert.Equal(2, lines[1].OldLine);
        Assert.Equal(2, lines[2].NewLine);
        Assert.Equal((1, 1), TextDiff.Stats(lines));
    }

    // ---------- Snippet writer ----------

    [Fact]
    public async Task SnippetWriter_ProposesFixWithDiffAndSyntaxCheck_NeverWrites()
    {
        Guid card = Guid.NewGuid();
        var builder = new CodeTaskPacketBuilder(new LinkedFolderFileReader());
        CodeTaskPacket packet = builder.Build(new CodeTaskBuildRequest(
        [
            new CodeTaskSource(CodeTaskSourceKind.Code, "public string Name(Customer? c)\n{\n    return c.Name;\n}", "Name helper", "csharp", card),
            new CodeTaskSource(CodeTaskSourceKind.Text, "Goal: return \"unknown\" when the customer is null")
        ], []));
        var model = new FakeCodeModel("Here you go:\n```csharp\npublic string Name(Customer? c)\n{\n    return c?.Name ?? \"unknown\";\n}\n```\nThis fixes it.");

        SnippetWriteOutcome outcome = await new SnippetWriter(model, _syntax).WriteAsync(packet, null, AiModelTier.Tiny);

        Assert.True(outcome.Succeeded, outcome.Message);
        SnippetProposal proposal = outcome.Proposal!;
        Assert.Equal("public string Name(Customer? c)\n{\n    return c?.Name ?? \"unknown\";\n}", proposal.Code);
        Assert.Equal("csharp", proposal.Language);
        Assert.True(proposal.IsFix);
        Assert.Equal(card, proposal.OriginalCardId);
        Assert.Equal((1, 1), proposal.DiffStats);
        Assert.True(proposal.Syntax.IsValid, proposal.Syntax.Summary);
        Assert.Contains("-    return c.Name;", proposal.UnifiedDiff);
        CodeModelRequest request = Assert.Single(model.Requests);
        Assert.Equal(CodeModelPurpose.WriteCode, request.Purpose);
        Assert.Contains("CODE TO FIX:\n```csharp\npublic string Name(Customer? c)", request.UserPrompt.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.DoesNotContain("1| ", request.UserPrompt);
    }

    [Fact]
    public void EnclosingBlock_FindsTheMethodAroundTheFocusLine()
    {
        string[] lines =
        [
            "{",
            "    private int _x;",
            "",
            "    public int Get(int a)",
            "    {",
            "        if (a > 0) { return a; }",
            "        return _x;",
            "    }",
            "}"
        ];

        Assert.Equal((3, 7), SnippetWriter.EnclosingBlock(lines, 6, "csharp"));
        Assert.Equal((0, 8), SnippetWriter.EnclosingBlock(lines, 1, "csharp"));
        Assert.Equal((1, 2), SnippetWriter.EnclosingBlock(["x = 1", "def f(a):", "    return a", "y = 2"], 2, "python"));
    }

    [Fact]
    public void Dedent_RemovesSharedIndentation() =>
        Assert.Equal("a()\n{\n    b();\n}", SnippetWriter.Dedent("    a()\n    {\n        b();\n    }"));

    [Fact]
    public async Task SnippetWriter_UnchangedReply_SaysNoFixWasProposed()
    {
        var builder = new CodeTaskPacketBuilder(new LinkedFolderFileReader());
        CodeTaskPacket packet = builder.Build(new CodeTaskBuildRequest(
            [new CodeTaskSource(CodeTaskSourceKind.Code, "int A() => 1;", "A", "csharp", Guid.NewGuid())], []));

        SnippetWriteOutcome outcome = await new SnippetWriter(new FakeCodeModel("```csharp\nint A() => 1;\n```"), _syntax).WriteAsync(packet, null, AiModelTier.Tiny);

        Assert.True(outcome.Succeeded);
        Assert.Contains("unchanged", outcome.Message);
    }

    [Fact]
    public void StripLineNumbers_RemovesEchoedNumbering()
    {
        Assert.Equal("int a = 1;\nint b = 2;", SnippetWriter.StripLineNumbers("  1| int a = 1;\n>>2| int b = 2;"));
        Assert.Equal("x | y", SnippetWriter.StripLineNumbers("x | y"));
    }

    [Theory]
    [InlineData("Qwen/Qwen2.5-Coder-0.5B", false)]
    [InlineData("Qwen/Qwen2.5-Coder-0.5B-Instruct", true)]
    [InlineData("Qwen/Qwen3-0.6B", true)]
    [InlineData("Qwen/Qwen3-0.6B-Base", false)]
    public void IdrakInstructDetection(string name, bool expected) =>
        Assert.Equal(expected, IdrakCodeCheckModel.LooksInstructTuned(name));

    [Fact]
    public async Task SnippetWriter_CannotRun_ReturnsTheCanRunMessage()
    {
        CodeTaskPacket packet = new() { Goal = "Add two numbers", GoalSource = PacketFieldSource.Explicit };

        SnippetWriteOutcome outcome = await new SnippetWriter(new FakeCodeModel("", canRun: false), _syntax).WriteAsync(packet, null, AiModelTier.Tiny);

        Assert.False(outcome.Succeeded);
        Assert.Contains("Can't run", outcome.Message);
        Assert.Null(outcome.Proposal);
    }

    [Theory]
    [InlineData("```python\ndef f():\n    return 1\n```", "def f():\n    return 1", "python")]
    [InlineData("```js\nconst a = 1;", "const a = 1;", "js")]
    [InlineData("Sure! Here is the function:\npublic int A() => 1;", "public int A() => 1;", null)]
    public void ExtractCode_HandlesFencesUnclosedFencesAndProse(string reply, string code, string? language)
    {
        (string extracted, string? lang) = SnippetWriter.ExtractCode(reply);

        Assert.Equal(code, extracted);
        Assert.Equal(language, lang);
    }

    // ---------- Executor extension point ----------

    [Fact]
    public async Task Session_FollowsPlanApproveStepApproveApply()
    {
        var executor = new FakeExecutor();
        var session = new CodeTaskExecutionSession(executor, Request());
        var states = new List<CodeTaskSessionState>();
        session.Changed += s => states.Add(s.State);

        await session.PlanAsync();
        Assert.Equal(CodeTaskSessionState.AwaitingPlanApproval, session.State);
        await session.PlanAsync("smaller please");
        session.ApprovePlan();
        Assert.Equal(CodeTaskSessionState.ReadyForStep, session.State);

        await session.RunNextStepAsync();
        Assert.Equal(CodeTaskSessionState.AwaitingStepApproval, session.State);
        Assert.Contains("+c", session.PendingResult!.Changes[0].UnifiedDiff);
        await session.RedoStepAsync("use a guard clause");
        session.ApproveStep();

        await session.RunNextStepAsync();
        session.ApproveStep();
        Assert.Equal(CodeTaskSessionState.ReadyToApply, session.State);

        await session.ApplyAsync();
        Assert.Equal(CodeTaskSessionState.Completed, session.State);
        Assert.Equal(["plan:", "plan:smaller please", "step:s1::0", "step:s1:use a guard clause:0", "step:s2::1", "apply:2"], executor.Calls);
        Assert.Equal(2, session.ApplyResult!.AppliedFiles.Count);
        Assert.Contains(CodeTaskSessionState.Planning, states);
    }

    [Fact]
    public async Task Session_RefusesOutOfOrderActions()
    {
        var session = new CodeTaskExecutionSession(new FakeExecutor(), Request());

        Assert.Throws<InvalidOperationException>(() => session.ApprovePlan());
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.RunNextStepAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ApplyAsync());

        await session.PlanAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.RunNextStepAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.ApplyAsync());
    }

    [Fact]
    public async Task Session_CancelStopsARunningStep()
    {
        var executor = new FakeExecutor { BlockStep = new TaskCompletionSource() };
        var session = new CodeTaskExecutionSession(executor, Request());
        await session.PlanAsync();
        session.ApprovePlan();

        Task running = session.RunNextStepAsync();
        Assert.Equal(CodeTaskSessionState.RunningStep, session.State);
        session.Cancel();
        await running;

        Assert.Equal(CodeTaskSessionState.Cancelled, session.State);
        Assert.Null(session.PendingResult);
        Assert.DoesNotContain(executor.Calls, c => c.StartsWith("apply", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Session_SkipStepAndApplyOnlyApproved()
    {
        var executor = new FakeExecutor();
        var session = new CodeTaskExecutionSession(executor, Request());
        await session.PlanAsync();
        session.ApprovePlan();
        session.SkipStep();
        await session.RunNextStepAsync();
        session.ApproveStep();
        await session.ApplyAsync();

        Assert.Equal(["s1"], session.SkippedStepIds);
        Assert.Contains("apply:1", executor.Calls);
    }

    // ---------- Alignment with agent L's validation runner ----------

    [Fact]
    public void Validation_PacketTargetAndStagedChanges_MapToFolderAndOverlays()
    {
        CodeTaskPacket packet = new() { TargetRepoFolder = @"C:\repo", LinkedFolders = [@"C:\repo"] };
        CodeFileChange[] changes =
        [
            new("src\\A.cs", CodeFileChangeKind.Modify, "old", "v1"),
            new("src/B.cs", CodeFileChangeKind.Add, null, "new"),
            new("src/A.cs", CodeFileChangeKind.Modify, "v1", "v2"),
            new("src/Gone.cs", CodeFileChangeKind.Delete, "x", null)
        ];

        ValidationRequest request = CodeTaskValidation.ForPacket(packet, changes)!;

        Assert.Equal(@"C:\repo", request.FolderPath);
        Assert.False(request.IsSnippet);
        Assert.Equal(2, request.Overlays.Count);
        Assert.Equal("v2", request.Overlays.Single(o => o.RelativePath == "src/A.cs").Content);
        Assert.Equal(["src/Gone.cs"], CodeTaskValidation.UnsupportedDeletions(changes));
    }

    [Fact]
    public void Validation_WithoutTargetFolder_UsesTheSnippet_OrNothing()
    {
        CodeTaskPacket packet = new() { Snippets = [new CodeSnippet("print(1)", "python")] };

        ValidationRequest request = CodeTaskValidation.ForPacket(packet)!;

        Assert.True(request.IsSnippet);
        Assert.Equal("python", request.SnippetLanguage);
        Assert.Null(CodeTaskValidation.ForPacket(new CodeTaskPacket()));
    }

    [Fact]
    public void StepContext_StagedChanges_CollectsApprovedChanges()
    {
        var change = new CodeFileChange("a.cs", CodeFileChangeKind.Modify, "a", "b");
        var context = new CodeTaskStepContext(Request(), new CodeTaskPlan("p", [], []),
            new CodeTaskPlanStep("v", "Validate", "Build and test", CodeTaskStepKind.Validate, []),
            [new CodeTaskStepResult("s1", true, "ok", [change])], null, null);

        Assert.Equal([change], context.StagedChanges);
    }

    [Fact]
    public void Registry_HidesThePlaceholderExecutor()
    {
        var registry = new CodeTaskExecutorRegistry([new PlannedAdapterAgentExecutor()]);
        CodeTaskPacket packet = new();

        Assert.Single(registry.All);
        Assert.Empty(registry.AvailableFor(packet));
        Assert.False(registry.Find("adapter-agent.claude-code")!.GetAvailability(packet).IsAvailable);
    }

    [Theory]
    [InlineData("Qwen/Qwen3-0.6B/c1899de289a0", "Qwen3-0.6B")]
    [InlineData("Qwen/Qwen2.5-Coder-0.5B", "Qwen2.5-Coder-0.5B")]
    [InlineData("tiny-model", "tiny-model")]
    public void IdrakModelShortName_SkipsSnapshotHashes(string name, string expected) =>
        Assert.Equal(expected, IdrakCodeCheckModel.ShortName(name));

    [Fact]
    public void CodeChecker_IsAnE1CatalogFeatureWithTheRuleBasedFallback()
    {
        // The Checker's tier requests go through E1's tier policy; its row in Settings → AI & Models comes from the catalog.
        Maswadda.Application.Ai.AiFeatureDescriptor feature = Maswadda.Application.Ai.AiFeatureCatalog.Get(Maswadda.Application.Ai.AiFeatureId.CodeChecker);
        Assert.Equal(AiModelTier.Tiny, feature.MinimumTier);
        Assert.False(feature.RequiresAi);
        Assert.Equal("rule-based checks", feature.FallbackDescription);
    }

    private static CodeTaskExecutionRequest Request() =>
        new(new CodeTaskPacket { Goal = "Fix it", TargetRepoFolder = @"C:\repo", LinkedFolders = [@"C:\repo"] }, null, "# Task", AiModelTier.Tiny);
}
