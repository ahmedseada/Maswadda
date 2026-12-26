using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class CounterElementCoreTests
{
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
