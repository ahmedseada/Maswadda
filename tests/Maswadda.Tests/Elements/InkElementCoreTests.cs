using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class InkElementCoreTests
{
    [Fact]
    public void AddStroke_DropsNearDuplicatePointsButKeepsTheEndPoint_AndRounds()
    {
        InkElementCore ink = new();
        InkStrokeData? stroke = ink.AddStroke([new(0, 0), new(0.2, 0.1), new(10.04, 0), new(10.3, 0.2)]);

        Assert.NotNull(stroke);
        Assert.Equal([0, 0, 10, 0, 10.3, 0.2], stroke.Points);
        Assert.Equal(3, stroke.PointCount);
        Assert.Equal(InkElementCore.DefaultPenColor, stroke.Color);
        Assert.False(stroke.IsHighlighter);
    }

    [Fact]
    public void AddStroke_UsesTheSelectedTool()
    {
        InkElementCore ink = new();
        ink.SetHighlighter("#4ADE80", 20);
        InkStrokeData? stroke = ink.AddStroke([new(0, 0), new(30, 0)]);
        Assert.NotNull(stroke);
        Assert.True(stroke.IsHighlighter);
        Assert.Equal("#4ADE80", stroke.Color);
        Assert.Equal(20, stroke.Thickness);

        ink.SetPen("#DC2626", 999);
        Assert.Equal(InkTool.Pen, ink.Tool);
        Assert.Equal(InkElementCore.MaxThickness, ink.AddStroke([new(1, 1), new(5, 5)])!.Thickness);
    }

    [Fact]
    public void AddStroke_IgnoresEmptyAndNonFiniteInput()
    {
        InkElementCore ink = new();
        Assert.Null(ink.AddStroke([]));
        Assert.Null(ink.AddStroke([new(double.NaN, 1)]));
        Assert.True(ink.IsEmpty);
    }

    [Fact]
    public void EraseAt_RemovesOnlyStrokesItTouches()
    {
        InkElementCore ink = new();
        ink.AddStroke([new(0, 0), new(100, 0)]);
        ink.AddStroke([new(0, 50), new(100, 50)]);

        Assert.Equal(0, ink.EraseAt(new InkPoint(50, 25), 5));
        Assert.Equal(1, ink.EraseAt(new InkPoint(50, 3), 2));
        Assert.Single(ink.Strokes);
        Assert.Equal(50, ink.Strokes[0].GetPoint(0).Y);

        ink.Clear();
        Assert.True(ink.IsEmpty);
    }

    [Fact]
    public void GetBounds_IncludesStrokeThickness()
    {
        InkElementCore ink = new();
        Assert.Null(ink.GetBounds());
        ink.SetPen("#000000", 4);
        ink.AddStroke([new(10, 20), new(110, 70)]);
        Assert.Equal((8.0, 18.0, 104.0, 54.0), ink.GetBounds());
    }

    [Fact]
    public void ToSvg_DrawsEachStroke_HighlighterIsTranslucent()
    {
        InkElementCore ink = new();
        ink.AddStroke([new(1, 2), new(3, 4)]);
        ink.SetHighlighter("#FACC15", 14);
        ink.AddStroke([new(5, 5)]);

        string svg = ink.ToSvg(200, 100, "#FFFFFF");
        Assert.StartsWith("<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"200\" height=\"100\"", svg, StringComparison.Ordinal);
        Assert.Contains("<rect width=\"100%\" height=\"100%\" fill=\"#FFFFFF\"/>", svg, StringComparison.Ordinal);
        Assert.Contains("d=\"M1 2 L3 4\"", svg, StringComparison.Ordinal);
        Assert.Contains("d=\"M5 5 L5 5\"", svg, StringComparison.Ordinal);
        Assert.Contains("stroke-opacity=\"0.4\"", svg, StringComparison.Ordinal);
        Assert.EndsWith("</svg>", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void SaveLoad_RoundTripsStrokesAndToolSettings()
    {
        InkElementCore ink = new();
        ink.SetPen("#2563EB", 4);
        ink.AddStroke([new(0, 0), new(12.5, 7.25)]);
        ink.SelectTool(InkTool.Eraser);

        string json = ink.Save();
        Assert.Contains("\"tool\":\"Eraser\"", json, StringComparison.Ordinal);

        InkElementCore reloaded = InkElementCore.Load(json);
        Assert.Equal(InkTool.Eraser, reloaded.Tool);
        Assert.Equal("#2563EB", reloaded.Data.PenColor);
        InkStrokeData stroke = Assert.Single(reloaded.Strokes);
        Assert.Equal([0, 0, 12.5, 7.3], stroke.Points);
    }

    [Fact]
    public void ReplaceStrokes_DropsStrokesWithoutPoints()
    {
        InkElementCore ink = new();
        ink.ReplaceStrokes([new InkStrokeData { Points = [1, 2] }, new InkStrokeData { Points = [] }]);
        Assert.Single(ink.Strokes);
    }

    [Fact]
    public void Text_DescribesTheDrawing()
    {
        InkElementCore ink = new();
        Assert.Equal("Empty drawing", ink.ToPlainText());
        ink.AddStroke([new(0, 0), new(5, 5)]);
        Assert.Equal("Drawing (1 stroke)", ink.ToPlainText());
        ink.AddStroke([new(0, 9), new(5, 9)]);
        Assert.Equal("## Sketch\n\n_Drawing (2 strokes)_", ink.ToMarkdown("Sketch"));
    }
}
