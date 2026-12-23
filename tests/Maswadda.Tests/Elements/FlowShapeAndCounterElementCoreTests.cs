using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class FlowShapeAndCounterElementCoreTests
{
    [Fact]
    public void FlowShape_PathDataUsesInvariantNumbersForEveryShape()
    {
        Assert.Equal("M 1,1 L 199,1 L 199,99 L 1,99 Z", FlowShapeGeometry.PathData(FlowShapeKind.Process, 200, 100));
        Assert.Equal("M 100,1 L 199,50 L 100,99 L 1,50 Z", FlowShapeGeometry.PathData(FlowShapeKind.Decision, 200, 100));
        foreach (FlowShapeKind kind in FlowShapeElementCore.AllShapes)
        {
            string path = FlowShapeGeometry.PathData(kind, 180.5, 90.25);
            Assert.StartsWith("M ", path, StringComparison.Ordinal);
            Assert.DoesNotContain(";", path, StringComparison.Ordinal);
            Assert.Matches(@"^[MLAQTZ0-9 ,.\-]+$", path);
        }

        Assert.Contains(" A ", FlowShapeGeometry.PathData(FlowShapeKind.Terminator, 180, 80), StringComparison.Ordinal);
        Assert.Contains(" Q ", FlowShapeGeometry.PathData(FlowShapeKind.Document, 180, 80), StringComparison.Ordinal);
        Assert.Equal(2, FlowShapeGeometry.PathData(FlowShapeKind.Database, 160, 130).Split('M').Length - 1);
    }

    [Fact]
    public void FlowShape_TextAreaFitsInsideTheShape()
    {
        ShapeRect diamond = FlowShapeGeometry.TextArea(FlowShapeKind.Decision, 200, 140);
        Assert.Equal(new ShapeRect(50, 35, 100, 70), diamond);

        foreach (FlowShapeKind kind in FlowShapeElementCore.AllShapes)
        {
            ShapeRect area = FlowShapeGeometry.TextArea(kind, 200, 120);
            Assert.True(area.X >= 0 && area.Y >= 0 && area.X + area.Width <= 200 && area.Y + area.Height <= 120, kind.ToString());
            Assert.True(area.Width > 0 && area.Height > 0, kind.ToString());
        }

        ShapeRect tiny = FlowShapeGeometry.TextArea(FlowShapeKind.Process, 10, 10);
        Assert.Equal(0, tiny.Width);
    }

    [Fact]
    public void FlowShape_AnchorsSitOnTheOutline()
    {
        Assert.Equal(new ShapePoint(100, 0), FlowShapeGeometry.Anchor(FlowShapeKind.Decision, 200, 100, ShapeAnchorSide.Top));
        Assert.Equal(new ShapePoint(200, 50), FlowShapeGeometry.Anchor(FlowShapeKind.Decision, 200, 100, ShapeAnchorSide.Right));
        Assert.Equal(new ShapePoint(10, 50), FlowShapeGeometry.Anchor(FlowShapeKind.InputOutput, 100, 100, ShapeAnchorSide.Left));
        Assert.Equal(new ShapePoint(90, 50), FlowShapeGeometry.Anchor(FlowShapeKind.InputOutput, 100, 100, ShapeAnchorSide.Right));
        Assert.Equal(new ShapePoint(50, 90), FlowShapeGeometry.Anchor(FlowShapeKind.Document, 100, 100, ShapeAnchorSide.Bottom));
    }

    [Fact]
    public void FlowShape_NextShapeCyclesThroughAllSix()
    {
        var core = new FlowShapeElementCore();
        var seen = new List<FlowShapeKind> { core.Shape };
        for (int i = 0; i < 6; i++)
        {
            seen.Add(core.NextShape());
        }

        Assert.Equal(
            [FlowShapeKind.Process, FlowShapeKind.Decision, FlowShapeKind.Terminator, FlowShapeKind.InputOutput, FlowShapeKind.Document, FlowShapeKind.Database, FlowShapeKind.Process],
            seen);
    }

    [Fact]
    public void FlowShape_SerializationAndFormatters()
    {
        FlowShapeElementCore core = FlowShapeElementCore.Create(FlowShapeKind.Decision);
        core.Text = "Is the *input* valid?";

        FlowShapeElementCore reloaded = FlowShapeElementCore.Load(core.Save());

        Assert.Equal(FlowShapeKind.Decision, reloaded.Shape);
        Assert.Equal("Is the *input* valid?", reloaded.ToPlainText());
        Assert.Equal("## Check\n\n**Decision:** Is the \\*input\\* valid?", reloaded.ToMarkdown("Check"));
        Assert.Contains("\"shape\":\"Decision\"", core.Save(), StringComparison.Ordinal);
        Assert.Equal("Condition?", FlowShapeElementCore.Create(FlowShapeKind.Decision).Text);
        Assert.Equal("Start / End", FlowShapeElementCore.DisplayName(FlowShapeKind.Terminator));
        Assert.Equal((200, 140), FlowShapeElementCore.DefaultSize(FlowShapeKind.Decision));
    }

    [Fact]
    public void FlowShape_LoadToleratesPlainTextAndUnknownShapeNumbers()
    {
        Assert.Equal(("legacy label", FlowShapeKind.Process), (FlowShapeElementCore.Load("legacy label").Text, FlowShapeElementCore.Load("legacy label").Shape));
        Assert.Equal(FlowShapeKind.Process, FlowShapeElementCore.Load("{\"shape\":99,\"text\":\"x\"}").Shape);
        Assert.Equal(FlowShapeKind.Database, FlowShapeElementCore.Load("{\"shape\":5,\"text\":\"x\"}").Shape);
    }

    [Fact]
    public void Counter_IncrementDecrementResetWithCustomStep()
    {
        var core = new CounterElementCore();
        core.Increment();
        core.Increment();
        core.Decrement();
        Assert.Equal(1, core.Value);

        core.Step = 0.1m;
        core.Step = -5;
        for (int i = 0; i < 3; i++)
        {
            core.Increment();
        }

        Assert.Equal(1.3m, core.Value);
        Assert.Equal("1.3", core.ValueText);

        core.ResetValue = 10;
        core.Reset();
        Assert.Equal(10, core.Value);
        core.Value = -4;
        Assert.Equal("-4", core.DisplayText);
    }

    [Fact]
    public void Counter_ProgressModeClampsAndComputesPercentAndBar()
    {
        var core = new CounterElementCore(new CounterElementData { Mode = CounterMode.Progress, Target = 8, Step = 3, Unit = "pages" });

        core.Increment();
        Assert.Equal(37.5, core.Percent);
        Assert.Equal("3 / 8 pages (38%)", core.DisplayText);
        Assert.Equal("████████░░░░░░░░░░░░", core.ProgressBar());

        core.Increment();
        core.Increment();
        Assert.Equal(8, core.Value);
        Assert.True(core.IsComplete);
        Assert.Equal("██████████", core.ProgressBar(10));

        core.Decrement();
        core.Decrement();
        core.Decrement();
        Assert.Equal(0, core.Value);

        core.Value = 6;
        core.Target = 4;
        Assert.Equal(4, core.Value);
        core.Target = 0;
        Assert.Equal(4, core.Target);
    }

    [Fact]
    public void Counter_SerializationAndFormatters()
    {
        var core = new CounterElementCore(new CounterElementData { Mode = CounterMode.Progress, Value = 45, Target = 100, Step = 5, Unit = "km" });

        CounterElementCore reloaded = CounterElementCore.Load(core.Save());

        Assert.Equal((CounterMode.Progress, 45m, 100m, 5m, "km"), (reloaded.Mode, reloaded.Value, reloaded.Target, reloaded.Step, reloaded.Unit));
        Assert.Equal("45 / 100 km (45%)", reloaded.ToPlainText());
        Assert.Equal("## Run\n\n**45 / 100 km (45%)**\n\n`█████████░░░░░░░░░░░`", reloaded.ToMarkdown("Run"));
        Assert.Contains("\"mode\":\"Progress\"", core.Save(), StringComparison.Ordinal);

        var counter = new CounterElementCore(new CounterElementData { Value = 12 });
        Assert.Equal("## Cups\n\n**12**", counter.ToMarkdown("Cups"));
    }

    [Fact]
    public void Counter_LoadAcceptsBareNumberAndRepairsBadStep()
    {
        Assert.Equal(7.5m, CounterElementCore.Load("7,5").Value);
        Assert.Equal(0, CounterElementCore.Load("not a number").Value);

        CounterElementCore repaired = CounterElementCore.Load("{\"step\":0,\"target\":-3,\"value\":2}");
        Assert.Equal((1m, 100m, 2m), (repaired.Step, repaired.Target, repaired.Value));
    }
}
