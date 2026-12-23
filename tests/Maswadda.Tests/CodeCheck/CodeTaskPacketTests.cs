using Maswadda.Application.CodeCheck;
using Maswadda.Infrastructure.CodeCheck;
using Xunit;
using Maswadda.Application.Models;

namespace Maswadda.Tests.CodeCheck;

/// <summary>A tiny sample repo on disk with a real-looking .NET bug, shared by packet, prompt and checker tests.</summary>
public sealed class SampleRepo : IDisposable
{
    public const string Trace = """
        Unhandled exception. System.NullReferenceException: Object reference not set to an instance of an object.
           at Shop.Orders.OrderService.Submit(Order order) in C:\agent\_work\1\s\src\Shop\Orders\OrderService.cs:line 14
           at Shop.Program.Main(String[] args) in C:\agent\_work\1\s\src\Shop\Program.cs:line 9
        """;

    public SampleRepo()
    {
        Root = Path.Combine(Path.GetTempPath(), $"MaswaddaCheckerRepo_{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(Root, "src", "Shop", "Orders"));
        File.WriteAllText(Path.Combine(Root, "src", "Shop", "Orders", "OrderService.cs"), """
            namespace Shop.Orders;

            public sealed class OrderService
            {
                private readonly ICustomerRepository _customers;

                public OrderService(ICustomerRepository customers) => _customers = customers;

                public Receipt Submit(Order order)
                {
                    // Looks up the customer and builds a receipt.
                    Customer? customer = _customers.Find(order.CustomerId);

                    string name = customer.Name.Trim();
                    return new Receipt(order.Id, name, order.Total);
                }
            }
            """);
        File.WriteAllText(Path.Combine(Root, "src", "Shop", "Program.cs"), """
            using Shop.Orders;

            var service = new OrderService(new InMemoryCustomers());
            var receipt = service.Submit(new Order(1, 42, 9.99m));
            Console.WriteLine(receipt);




            service.Submit(new Order(2, 404, 1m));
            """);
    }

    public string Root { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

[Trait("Category", "CodeCheck")]
public sealed class CodeTaskPacketTests : IDisposable
{
    private readonly SampleRepo _repo = new();
    private readonly CodeTaskPacketBuilder _builder = new(new LinkedFolderFileReader());

    public void Dispose() => _repo.Dispose();

    [Fact]
    public void Build_FromPastedTraceAndSections_ResolvesFilesAndReadsSections()
    {
        string pasted = $$"""
            Goal: Submitting an order for an unknown customer must not crash.

            {{SampleRepo.Trace}}

            Constraints:
            - Do not change the public API of OrderService.

            Acceptance criteria:
            - Submit returns a clear error for an unknown customer.
            - Existing orders still produce a receipt.
            """;

        CodeTaskPacket packet = _builder.Build(new CodeTaskBuildRequest(
            [new CodeTaskSource(CodeTaskSourceKind.Text, pasted)], [_repo.Root]));

        Assert.Equal("Submitting an order for an unknown customer must not crash.", packet.Goal);
        Assert.Equal(PacketFieldSource.Explicit, packet.GoalSource);
        Assert.Equal(["Do not change the public API of OrderService."], packet.Constraints);
        Assert.Equal(2, packet.AcceptanceCriteria.Count);
        Assert.Equal(PacketFieldSource.Explicit, packet.CriteriaSource);

        ParsedError error = Assert.Single(packet.Errors);
        Assert.Equal("System.NullReferenceException", error.ErrorType);

        ResolvedFileExcerpt file = packet.Files.First();
        Assert.True(file.IsResolved, file.Problem);
        Assert.Equal("src/Shop/Orders/OrderService.cs", file.RelativePath);
        Assert.Equal(14, file.FocusLine);
        Assert.Contains(file.Lines, l => l.Contains("customer.Name.Trim()", StringComparison.Ordinal));
        Assert.Equal(_repo.Root, packet.TargetRepoFolder);
        Assert.Empty(packet.Snippets);
        Assert.DoesNotContain("NullReferenceException", packet.Notes);
    }

    [Fact]
    public void Build_FromCards_CodeCardIsSnippetTaskListIsCriteria()
    {
        Guid codeCard = Guid.NewGuid();
        Guid taskCard = Guid.NewGuid();
        CodeTaskPacket packet = _builder.Build(new CodeTaskBuildRequest(
        [
            new CodeTaskSource(CodeTaskSourceKind.Code, "def total(items):\n    return sum(i.price for i in items)\n", "Billing", "py", codeCard),
            new CodeTaskSource(CodeTaskSourceKind.TaskList, "[ ] Returns 0 for an empty list\n[x] Sums prices", "Fix billing totals", null, taskCard)
        ], [], CodeTaskOrigin.SelectedCards));

        CodeSnippet snippet = Assert.Single(packet.Snippets);
        Assert.Equal("python", snippet.Language);
        Assert.Equal(codeCard, snippet.SourceCardId);
        Assert.Equal("Fix billing totals", packet.Goal);
        Assert.Equal(["Returns 0 for an empty list", "Sums prices"], packet.AcceptanceCriteria);
        Assert.Equal([codeCard, taskCard], packet.SourceCardIds);
        Assert.Null(packet.TargetRepoFolder);
    }

    [Fact]
    public void Build_FencedAndUnfencedCode_AreExtractedWithLanguages()
    {
        const string pasted = """
            Why does this return null sometimes?

            ```ts
            export function first<T>(xs: T[]): T | undefined { return xs[0]; }
            ```

            public int Add(int a, int b)
            {
                return a + b;
            }
            """;

        CodeTaskPacket packet = _builder.Build(new CodeTaskBuildRequest([new CodeTaskSource(CodeTaskSourceKind.Text, pasted)], []));

        Assert.Equal(2, packet.Snippets.Count);
        Assert.Equal("typescript", packet.Snippets[0].Language);
        Assert.Equal("csharp", packet.Snippets[1].Language);
        Assert.Contains("Why does this return null sometimes?", packet.Notes);
        Assert.Equal(PacketFieldSource.Missing, packet.GoalSource);
    }

    [Fact]
    public void Build_WithoutLinkedFolder_WarnsAndKeepsUnresolvedFiles()
    {
        CodeTaskPacket packet = _builder.Build(new CodeTaskBuildRequest([new CodeTaskSource(CodeTaskSourceKind.Text, SampleRepo.Trace)], []));

        Assert.All(packet.Files, f => Assert.False(f.IsResolved));
        Assert.Contains(packet.Warnings, w => w.Contains("no linked folder", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Build_FileMentionInText_IsResolved()
    {
        CodeTaskPacket packet = _builder.Build(new CodeTaskBuildRequest(
            [new CodeTaskSource(CodeTaskSourceKind.Text, "Explain what Orders/OrderService.cs:9 does.")], [_repo.Root]));

        ResolvedFileExcerpt file = Assert.Single(packet.Files);
        Assert.True(file.IsResolved, file.Problem);
        Assert.Equal(9, file.FocusLine);
    }

    [Fact]
    public void GoalDrafter_Rules_FillMissingGoalAndCriteriaButKeepExplicitOnes()
    {
        CodeTaskPacket packet = _builder.Build(new CodeTaskBuildRequest([new CodeTaskSource(CodeTaskSourceKind.Text, SampleRepo.Trace)], [_repo.Root]));

        CodeTaskPacket drafted = CodeTaskGoalDrafter.DraftWithRules(packet);

        Assert.Equal(PacketFieldSource.DraftedByRules, drafted.GoalSource);
        Assert.Contains("NullReferenceException", drafted.Goal);
        Assert.Contains("at src/Shop/Orders/OrderService.cs:14", drafted.Goal);
        Assert.Equal(PacketFieldSource.DraftedByRules, drafted.CriteriaSource);
        Assert.Contains(drafted.AcceptanceCriteria, c => c.Contains("no longer occurs", StringComparison.Ordinal));

        CodeTaskPacket explicitGoal = packet with { Goal = "Keep it", GoalSource = PacketFieldSource.EditedByUser };
        Assert.Equal("Keep it", CodeTaskGoalDrafter.DraftWithRules(explicitGoal).Goal);
    }

    [Fact]
    public async Task GoalDrafter_Model_ParsesGoalAndCriteria_AndFallsBackWhenUnavailable()
    {
        CodeTaskPacket packet = _builder.Build(new CodeTaskBuildRequest([new CodeTaskSource(CodeTaskSourceKind.Text, SampleRepo.Trace)], [_repo.Root]));
        var assistant = new FakeTextAssistant("<think></think>GOAL: Handle unknown customers in Submit.\n- Unknown customer gives a clear error\n- Known customers still get a receipt");

        GoalDraftOutcome outcome = await new CodeTaskGoalDrafter(assistant).DraftWithModelAsync(packet);

        Assert.True(outcome.UsedModel);
        Assert.Equal("Handle unknown customers in Submit.", outcome.Packet.Goal);
        Assert.Equal(PacketFieldSource.DraftedByModel, outcome.Packet.GoalSource);
        Assert.Equal(2, outcome.Packet.AcceptanceCriteria.Count);

        GoalDraftOutcome fallback = await new CodeTaskGoalDrafter(new FakeTextAssistant(null)).DraftWithModelAsync(packet);
        Assert.False(fallback.UsedModel);
        Assert.Equal(PacketFieldSource.DraftedByRules, fallback.Packet.GoalSource);
        Assert.StartsWith("Drafted by rules", fallback.Message);
    }

    [Fact]
    public void ClaudePrompt_ContainsContextFilesErrorDoneAndConstraints()
    {
        CodeTaskPacket packet = CodeTaskGoalDrafter.DraftWithRules(_builder.Build(new CodeTaskBuildRequest(
            [new CodeTaskSource(CodeTaskSourceKind.Text, SampleRepo.Trace + "\nConstraints:\n- Keep the public API.")],
            [_repo.Root],
            CodeTaskOrigin.PastedText,
            "Shop bugs")));
        CheckerResult findings = RuleBasedChecker.Check(packet, CheckerMode.Diagnose, AiModelTier.Tiny, "Rule-based (no model)");

        string prompt = ClaudeCodePromptRenderer.Render(packet, findings);

        Assert.StartsWith("# Task", prompt);
        Assert.Contains($"- Repository: `{_repo.Root}`", prompt);
        Assert.Contains("on the pad \"Shop bugs\"", prompt);
        Assert.Contains("## Error", prompt);
        Assert.Contains("System.NullReferenceException: Object reference not set", prompt);
        Assert.Contains("- ▶ `src/Shop/Orders/OrderService.cs:14` in `Shop.Orders.OrderService.Submit(Order order)`", prompt);
        Assert.Contains("### `src/Shop/Orders/OrderService.cs` lines", prompt);
        Assert.Contains("▶ 14 |         string name = customer.Name.Trim();", prompt);
        Assert.Contains("## Findings from Maswadda's rule-based local check", prompt);
        Assert.Contains("## What done means", prompt);
        Assert.Contains("- [ ] ", prompt);
        Assert.Contains("- Keep the public API.", prompt);
        Assert.Contains("## How to proceed", prompt);
    }

    [Fact]
    public void PacketPreview_ShowsFramesFilesAndSources()
    {
        CodeTaskPacket packet = _builder.Build(new CodeTaskBuildRequest([new CodeTaskSource(CodeTaskSourceKind.Text, SampleRepo.Trace)], [_repo.Root]));

        string preview = CodeTaskMarkdown.RenderPacketPreview(packet);

        Assert.Contains("Goal (missing)", preview);
        Assert.Contains("▶ src/Shop/Orders/OrderService.cs:14", preview);
        Assert.Contains("File ✔ src/Shop/Orders/OrderService.cs:14", preview);
    }
}
