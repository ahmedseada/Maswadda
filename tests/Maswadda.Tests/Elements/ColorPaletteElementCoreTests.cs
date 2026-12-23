using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class ColorPaletteElementCoreTests
{
    [Theory]
    [InlineData("#3B82F6", 59, 130, 246)]
    [InlineData("3b82f6", 59, 130, 246)]
    [InlineData("#abc", 0xAA, 0xBB, 0xCC)]
    [InlineData("#803B82F6", 59, 130, 246)]
    [InlineData("rgb(59, 130, 246)", 59, 130, 246)]
    [InlineData("RGBA(1,2,3,0.5)", 1, 2, 3)]
    [InlineData("hsl(0, 100%, 50%)", 255, 0, 0)]
    [InlineData("hsl(120deg, 100%, 25%)", 0, 128, 0)]
    public void ColorValue_TryParse_AcceptsCommonForms(string text, int r, int g, int b)
    {
        Assert.True(ColorValue.TryParse(text, out ColorValue color));
        Assert.Equal(new ColorValue((byte)r, (byte)g, (byte)b), color);
    }

    [Theory]
    [InlineData("")]
    [InlineData("#12")]
    [InlineData("#GGGGGG")]
    [InlineData("rgb(256, 0, 0)")]
    [InlineData("hsl(10, 120%, 50%)")]
    [InlineData("blue")]
    public void ColorValue_TryParse_RejectsInvalid(string text)
    {
        Assert.False(ColorValue.TryParse(text, out _));
    }

    [Fact]
    public void ColorValue_FormatsHexRgbAndHsl()
    {
        ColorValue blue = ColorValue.Parse("#3B82F6");

        Assert.Equal("#3B82F6", blue.ToHex());
        Assert.Equal("rgb(59, 130, 246)", blue.ToRgbString());
        Assert.Equal("hsl(217, 91%, 60%)", blue.ToHslString());
    }

    [Fact]
    public void ColorValue_HslRoundTripIsStable()
    {
        foreach (string hex in new[] { "#000000", "#FFFFFF", "#808080", "#3B82F6", "#F59E0B", "#10B981", "#8B5CF6", "#F43F5E" })
        {
            ColorValue color = ColorValue.Parse(hex);
            HslColor hsl = color.ToHsl();
            ColorValue back = ColorValue.FromHsl(hsl.H, hsl.S, hsl.L);
            Assert.Equal(color, back);
        }
    }

    [Fact]
    public void ContrastRatio_MatchesWcagReferenceValues()
    {
        Assert.Equal(21.0, ColorValue.ContrastRatio(ColorValue.Black, ColorValue.White), 3);
        Assert.Equal(1.0, ColorValue.ContrastRatio(ColorValue.White, ColorValue.White), 3);
        Assert.Equal(4.54, ColorValue.ContrastRatio(ColorValue.Parse("#767676"), ColorValue.White), 2);
        Assert.Equal(
            ColorValue.ContrastRatio(ColorValue.Parse("#3B82F6"), ColorValue.White),
            ColorValue.ContrastRatio(ColorValue.White, ColorValue.Parse("#3B82F6")),
            10);
    }

    [Fact]
    public void Contrast_ReportsWcagLevels()
    {
        ContrastReport grey = ColorValue.Contrast(ColorValue.Parse("#767676"), ColorValue.White);
        Assert.True(grey.PassesAA);
        Assert.False(grey.PassesAAA);
        Assert.Equal("AA", grey.Rating);
        Assert.Equal("4.54:1", grey.RatioText);

        ContrastReport light = ColorValue.Contrast(ColorValue.Parse("#999999"), ColorValue.White);
        Assert.Equal("Fail", light.Rating);
        Assert.False(light.PassesAALarge);

        Assert.Equal("AAA", ColorValue.Contrast(ColorValue.Black, ColorValue.White).Rating);
        Assert.Equal("AA Large", ColorValue.Contrast(ColorValue.Parse("#888888"), ColorValue.White).Rating);
    }

    [Fact]
    public void ReadableForeground_PicksBlackOnLightAndWhiteOnDark()
    {
        Assert.Equal(ColorValue.Black, ColorValue.Parse("#FEF3C7").ReadableForeground());
        Assert.Equal(ColorValue.White, ColorValue.Parse("#1E293B").ReadableForeground());
    }

    [Fact]
    public void Default_HasFiveSwatchesAndDarkOnLightContrastPair()
    {
        var core = new ColorPaletteElementCore();

        Assert.Equal(5, core.Swatches.Count);
        ContrastReport? report = core.GetContrast();
        Assert.NotNull(report);
        Assert.Equal("AAA", report.Rating);
    }

    [Fact]
    public void AddRemoveMoveRenameAndRecolour()
    {
        var core = new ColorPaletteElementCore(new ColorPaletteElementData());

        SwatchInfo? red = core.Add("rgb(255, 0, 0)", "Red");
        SwatchInfo? green = core.Add("#00FF00");
        SwatchInfo? blue = core.Add("hsl(240, 100%, 50%)", "  Blue \n");
        Assert.Null(core.Add("not a colour"));
        Assert.NotNull(red);
        Assert.NotNull(green);
        Assert.NotNull(blue);
        Assert.Equal(["#FF0000", "#00FF00", "#0000FF"], core.Swatches.Select(s => s.Hex));
        Assert.Equal("Blue", core.Swatches[2].Name);
        Assert.Equal("#00FF00", core.Swatches[1].DisplayName);

        Assert.True(core.Move(blue.Id, 0));
        Assert.Equal(["#0000FF", "#FF0000", "#00FF00"], core.Swatches.Select(s => s.Hex));
        Assert.True(core.MoveRight(blue.Id));
        Assert.False(core.MoveLeft(core.Swatches[0].Id));
        Assert.Equal(["#FF0000", "#0000FF", "#00FF00"], core.Swatches.Select(s => s.Hex));

        Assert.True(core.SetColor(green.Id, "#123"));
        Assert.False(core.SetColor(green.Id, "nope"));
        Assert.True(core.Rename(green.Id, "Navy-ish"));
        Assert.Equal(("#112233", "Navy-ish"), (core.Swatches[2].Hex, core.Swatches[2].Name));
        Assert.Equal("#112233", core.CopyText(green.Id));

        Assert.True(core.Remove(red.Id));
        Assert.False(core.Remove(red.Id));
        Assert.Equal(2, core.Swatches.Count);
    }

    [Fact]
    public void ContrastPair_IsChosenAndRepairedWhenASwatchIsRemoved()
    {
        var core = new ColorPaletteElementCore(new ColorPaletteElementData());
        SwatchInfo black = core.Add("#000000")!;
        SwatchInfo white = core.Add("#FFFFFF")!;
        SwatchInfo grey = core.Add("#767676")!;

        Assert.Equal((black.Id, white.Id), (core.ContrastForegroundId, core.ContrastBackgroundId));
        Assert.True(core.SetContrastPair(grey.Id, white.Id));
        Assert.Equal("AA", core.GetContrast()!.Rating);
        Assert.False(core.SetContrastPair("missing", white.Id));

        core.Remove(grey.Id);
        Assert.NotNull(core.ContrastForegroundId);
        Assert.NotEqual(core.ContrastForegroundId, core.ContrastBackgroundId);
        Assert.Equal(21.0, core.GetContrast()!.Ratio, 3);
    }

    [Fact]
    public void Serialization_RoundTripsSwatchesOrderNamesAndContrastPair()
    {
        var core = new ColorPaletteElementCore();
        SwatchInfo added = core.Add("#ABCDEF", "Sky")!;
        core.Move(added.Id, 0);
        core.SetContrastPair(core.Swatches[1].Id, added.Id);

        ColorPaletteElementCore reloaded = ColorPaletteElementCore.Load(core.Save());

        Assert.Equal(core.Swatches.Select(s => (s.Id, s.Hex, s.Name)), reloaded.Swatches.Select(s => (s.Id, s.Hex, s.Name)));
        Assert.Equal(core.ContrastForegroundId, reloaded.ContrastForegroundId);
        Assert.Equal(added.Id, reloaded.ContrastBackgroundId);
    }

    [Fact]
    public void Load_RepairsBadStoredDataAndParsesPastedHexList()
    {
        const string stored = """{"swatches":[{"id":"a","hex":"#fff"},{"id":"a","hex":"zzz"},{"id":"","hex":"#000"}],"contrastForegroundId":"gone"}""";
        ColorPaletteElementCore repaired = ColorPaletteElementCore.Load(stored);
        Assert.Equal(["#FFFFFF", "#000000"], repaired.Swatches.Select(s => s.Hex));
        Assert.Equal(2, repaired.Swatches.Select(s => s.Id).Distinct().Count());
        Assert.NotNull(repaired.GetContrast());

        ColorPaletteElementCore pasted = ColorPaletteElementCore.Load("#FF0000, #00FF00\nrgb(0, 0, 255)");
        Assert.Equal(["#FF0000", "#00FF00", "#0000FF"], pasted.Swatches.Select(s => s.Hex));
    }

    [Fact]
    public void Formatters_PlainLinesAndMarkdownTableWithContrast()
    {
        var core = new ColorPaletteElementCore(new ColorPaletteElementData());
        core.Add("#000000", "Ink");
        core.Add("#FFFFFF");

        Assert.Equal(
            "Ink  #000000  rgb(0, 0, 0)  hsl(0, 0%, 0%)\n#FFFFFF  rgb(255, 255, 255)  hsl(0, 0%, 100%)\nContrast Ink on #FFFFFF: 21:1 (AAA)",
            core.ToPlainText());
        Assert.Equal(
            "## Brand\n\n| Name | Hex | RGB | HSL |\n| --- | --- | --- | --- |\n" +
            "| Ink | `#000000` | rgb(0, 0, 0) | hsl(0, 0%, 0%) |\n" +
            "|  | `#FFFFFF` | rgb(255, 255, 255) | hsl(0, 0%, 100%) |\n\n" +
            "Contrast Ink on `#FFFFFF`: **21:1** (AAA)",
            core.ToMarkdown("Brand"));
    }
}
