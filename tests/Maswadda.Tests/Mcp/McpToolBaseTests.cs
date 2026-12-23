using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Nodes;
using Maswadda.Application.Mcp;
using Maswadda.Application.Models;
using Xunit;

namespace Maswadda.Tests.Mcp;

[Trait("Category", "Mcp")]
public sealed class McpToolBaseTests
{
    public enum Mood
    {
        Calm,
        VeryHappy
    }

    public sealed class SampleArgs
    {
        [Description("The board.")]
        public required Guid BoardId { get; init; }

        [Description("How many.")]
        [Range(1, 10)]
        public int Count { get; init; } = 3;

        [Description("Optional label.")]
        [StringLength(5)]
        public string? Label { get; init; }

        public Mood? Mood { get; init; }

        [RegularExpression("^#[0-9a-fA-F]{6}$")]
        public string? Color { get; init; }
    }

    private sealed class EchoTool(McpToolServices services, McpToolAccess access = McpToolAccess.Read, Func<CancellationToken, Task>? work = null, TimeSpan? timeout = null)
        : McpTool<SampleArgs>(services)
    {
        public override string Name => "echo";

        public override string Description => "Echo the arguments.";

        public override McpToolAccess Access => access;

        protected override TimeSpan Timeout => timeout ?? base.Timeout;

        protected override async Task<object?> ExecuteAsync(SampleArgs args, McpCallContext context, CancellationToken ct)
        {
            if (work is not null)
            {
                await work(ct);
            }

            return new { board = args.BoardId, count = args.Count, mood = args.Mood };
        }
    }

    private static readonly string BoardId = Guid.NewGuid().ToString();

    [Fact]
    public void Schema_IsGeneratedFromTypedArguments()
    {
        JsonObject schema = McpToolSchema.For<SampleArgs>();

        Assert.Equal("object", (string?)schema["type"]);
        JsonObject properties = schema["properties"]!.AsObject();
        Assert.Equal(["board_id", "count", "label", "mood", "color"], properties.Select(p => p.Key));
        Assert.Equal("string", (string?)properties["board_id"]!["type"]);
        Assert.Equal("uuid", (string?)properties["board_id"]!["format"]);
        Assert.Equal("The board.", (string?)properties["board_id"]!["description"]);
        Assert.Equal("integer", (string?)properties["count"]!["type"]);
        Assert.Equal(1.0, (double)properties["count"]!["minimum"]!);
        Assert.Equal(10.0, (double)properties["count"]!["maximum"]!);
        Assert.Equal("string", (string?)properties["label"]!["type"]);
        Assert.Equal(5, (int)properties["label"]!["maxLength"]!);
        Assert.Equal(["calm", "very_happy"], properties["mood"]!["enum"]!.AsArray().Select(v => (string?)v));
        Assert.Equal(["board_id"], schema["required"]!.AsArray().Select(v => (string?)v));
        Assert.False((bool)schema["additionalProperties"]!);
    }

    [Fact]
    public void Schema_IsAFreshCopyEachTime()
    {
        JsonObject first = McpToolSchema.For<SampleArgs>();
        first["properties"]!.AsObject().Remove("count");

        Assert.NotNull(McpToolSchema.For<SampleArgs>()["properties"]!["count"]);
    }

    [Theory]
    [InlineData("{}", "Missing required argument(s): 'board_id'")]
    [InlineData("{\"board_id\":\"B\",\"nope\":1}", "Unknown argument 'nope'")]
    [InlineData("{\"board_id\":\"B\",\"count\":42}", "Count")]
    [InlineData("{\"board_id\":\"B\",\"label\":\"far too long\"}", "Label")]
    [InlineData("{\"board_id\":\"B\",\"color\":\"red\"}", "Color")]
    [InlineData("{\"board_id\":\"not-a-guid\"}", "board_id")]
    [InlineData("{\"board_id\":\"B\",\"mood\":\"angry\"}", "mood")]
    public async Task InvalidArguments_GiveTheUniformError(string json, string expected)
    {
        var context = new McpTestContext();
        var tool = new EchoTool(context.Services);

        McpToolResult result = await tool.InvokeAsync(JsonNode.Parse(json.Replace("\"B\"", $"\"{BoardId}\""))!.AsObject(), McpCallContext.External);

        Assert.True(result.IsError);
        Assert.Equal(McpToolErrorCode.InvalidArguments, result.ErrorCode);
        Assert.Equal("invalid_arguments", (string?)McpTestContext.Json(result)["error"]!["code"]);
        Assert.Contains(expected, result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ValidArguments_RunAndSerializeInSnakeCase()
    {
        var context = new McpTestContext();
        var tool = new EchoTool(context.Services);

        McpToolResult result = await tool.InvokeAsync(new JsonObject { ["board_id"] = BoardId, ["mood"] = "very_happy" }, McpCallContext.External);

        Assert.False(result.IsError);
        JsonNode json = McpTestContext.Json(result);
        Assert.Equal(3, (int)json["count"]!);
        Assert.Equal("very_happy", (string?)json["mood"]);
        McpToolStats stats = Assert.Single(context.Monitor.Snapshot().Tools);
        Assert.Equal(("echo", 1L, 0L), (stats.Tool, stats.Calls, stats.Failures));
    }

    [Fact]
    public async Task ReadTools_NeverAskForConfirmation()
    {
        var prompt = new FakeConfirmationPrompt(false);
        var context = new McpTestContext(prompt: prompt);

        McpToolResult result = await new EchoTool(context.Services).InvokeAsync(new JsonObject { ["board_id"] = BoardId }, McpCallContext.External);

        Assert.False(result.IsError);
        Assert.Empty(prompt.Asked);
    }

    [Fact]
    public async Task WriteTools_AreDeniedWhenWritesAreOff()
    {
        var context = new McpTestContext(AppSettings.Default with { McpAllowWriteTools = false });

        McpToolResult result = await new EchoTool(context.Services, McpToolAccess.Write).InvokeAsync(new JsonObject { ["board_id"] = BoardId }, McpCallContext.External);

        Assert.Equal(McpToolErrorCode.PermissionDenied, result.ErrorCode);
        Assert.Contains("write tools are turned off", result.Message);
        Assert.Equal(1, context.Monitor.Snapshot().Tools[0].Denied);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task WriteTools_AskTheUserWhenConfirmationIsOn(bool answer, bool expectError)
    {
        var prompt = new FakeConfirmationPrompt(answer);
        var context = new McpTestContext(prompt: prompt);

        McpToolResult result = await new EchoTool(context.Services, McpToolAccess.Write).InvokeAsync(new JsonObject { ["board_id"] = BoardId }, new McpCallContext(McpCallOrigin.McpClient, "claude-code"));

        Assert.Equal(expectError, result.IsError);
        string asked = Assert.Single(prompt.Asked);
        Assert.Contains("claude-code wants to run 'echo'", asked);
    }

    [Fact]
    public async Task WriteTools_SkipConfirmationWhenTheSettingIsOffOrTheCallIsInApp()
    {
        var prompt = new FakeConfirmationPrompt(false);
        var noConfirm = new McpTestContext(AppSettings.Default with { McpConfirmWriteTools = false }, prompt);
        var inApp = new McpTestContext(prompt: prompt);

        Assert.False((await new EchoTool(noConfirm.Services, McpToolAccess.Write).InvokeAsync(new JsonObject { ["board_id"] = BoardId }, McpCallContext.External)).IsError);
        Assert.False((await new EchoTool(inApp.Services, McpToolAccess.Write).InvokeAsync(new JsonObject { ["board_id"] = BoardId }, McpCallContext.InApp)).IsError);
        Assert.Empty(prompt.Asked);
    }

    [Fact]
    public async Task WriteTools_AreDeniedWithoutAPrompt()
    {
        var context = new McpTestContext();

        McpToolResult result = await new EchoTool(context.Services, McpToolAccess.Write).InvokeAsync(new JsonObject { ["board_id"] = BoardId }, McpCallContext.External);

        Assert.Equal(McpToolErrorCode.PermissionDenied, result.ErrorCode);
    }

    [Fact]
    public async Task SlowCalls_TimeOut()
    {
        var context = new McpTestContext();
        var tool = new EchoTool(context.Services, work: ct => Task.Delay(Timeout.Infinite, ct), timeout: TimeSpan.FromMilliseconds(50));

        McpToolResult result = await tool.InvokeAsync(new JsonObject { ["board_id"] = BoardId }, McpCallContext.External);

        Assert.Equal(McpToolErrorCode.Timeout, result.ErrorCode);
    }

    [Fact]
    public async Task CallerCancellation_IsReportedAsCancelled()
    {
        var context = new McpTestContext();
        using var cts = new CancellationTokenSource();
        var tool = new EchoTool(context.Services, work: async ct =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
        });

        McpToolResult result = await tool.InvokeAsync(new JsonObject { ["board_id"] = BoardId }, McpCallContext.External, cts.Token);

        Assert.Equal(McpToolErrorCode.Cancelled, result.ErrorCode);
        Assert.Equal(1, context.Monitor.Snapshot().Tools[0].Cancelled);
    }

    [Fact]
    public async Task UnexpectedExceptions_BecomeInternalErrors()
    {
        var context = new McpTestContext();
        var tool = new EchoTool(context.Services, work: _ => throw new InvalidOperationException("boom"));

        McpToolResult result = await tool.InvokeAsync(new JsonObject { ["board_id"] = BoardId }, McpCallContext.External);

        Assert.Equal(McpToolErrorCode.Internal, result.ErrorCode);
        Assert.Contains("boom", result.Message);
        Assert.Equal("boom", context.Monitor.Snapshot().Tools[0].LastError?.Split(": ").Last());
    }

    [Fact]
    public async Task Catalog_RejectsUnknownToolsAndDuplicateNames()
    {
        var context = new McpTestContext();
        var catalog = new McpToolCatalog([new EchoTool(context.Services)]);

        McpToolResult result = await catalog.InvokeAsync("nope", null, McpCallContext.External);

        Assert.Equal(McpToolErrorCode.NotFound, result.ErrorCode);
        Assert.Contains("echo", result.Message);
        Assert.Throws<InvalidOperationException>(() => new McpToolCatalog([new EchoTool(context.Services), new EchoTool(context.Services)]));
    }

    [Fact]
    public void Histogram_ReadsPercentilesWithinABucket()
    {
        var histogram = new LatencyHistogram();
        for (int i = 1; i <= 100; i++)
        {
            histogram.Add(TimeSpan.FromMilliseconds(i));
        }

        Assert.InRange(histogram.Quantile(0.5), 47, 53);
        Assert.InRange(histogram.Quantile(0.99), 95, 104);
    }
}
