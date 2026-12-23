using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

[Trait("Category", "Elements")]
public sealed class LatexElementCoreTests
{
    [Theory]
    [InlineData(LatexElementCore.DefaultSource)]
    [InlineData(@"\frac{a}{b} + \sqrt[3]{x^{2}}")]
    [InlineData(@"\left( \frac{1}{2} \right)")]
    [InlineData(@"\begin{pmatrix} a & b \\ c & d \end{pmatrix}")]
    [InlineData(@"\{ x \mid x > 0 \} \% done % trailing comment with { brace")]
    [InlineData(@"\left\{ x \right.")]
    public void Validate_AcceptsWellFormedFormulas(string source) =>
        Assert.Empty(LatexElementCore.ValidateSource(source));

    [Fact]
    public void Validate_ReportsUnclosedBraceWithItsPosition()
    {
        ElementDiagnostic d = Assert.Single(LatexElementCore.ValidateSource("x = 1\n\\frac{a}{b"));
        Assert.Equal(2, d.Line);
        Assert.Equal(9, d.Column);
        Assert.Contains("never closed", d.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ReportsUnexpectedClosingBrace()
    {
        ElementDiagnostic d = Assert.Single(LatexElementCore.ValidateSource("a}"));
        Assert.Equal(1, d.Line);
        Assert.Equal(2, d.Column);
    }

    [Fact]
    public void Validate_ReportsMismatchedEnvironments()
    {
        IReadOnlyList<ElementDiagnostic> errors = LatexElementCore.ValidateSource("\\begin{matrix} a \\end{pmatrix}");
        Assert.Contains(errors, e => e.Message.Contains(@"\end{pmatrix} closes while \begin{matrix}", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Message.Contains(@"\begin{matrix} is never closed", StringComparison.Ordinal));

        ElementDiagnostic orphan = Assert.Single(LatexElementCore.ValidateSource(@"x \end{cases}"));
        Assert.Contains("has no matching", orphan.Message, StringComparison.Ordinal);
        Assert.Equal(3, orphan.Column);

        ElementDiagnostic noName = Assert.Single(LatexElementCore.ValidateSource(@"\begin x"));
        Assert.Contains("environment name", noName.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Validate_ReportsLeftRightPairing()
    {
        Assert.Contains("\\left has no matching \\right", Assert.Single(LatexElementCore.ValidateSource(@"\left( x")).Message, StringComparison.Ordinal);
        Assert.Contains("\\right has no matching \\left", Assert.Single(LatexElementCore.ValidateSource(@"x \right)")).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x^", "'^' needs something after it.")]
    [InlineData("{x_ }", "'_' needs something after it.")]
    [InlineData("a $ b", "Unexpected '$'")]
    [InlineData("a \\", "lone backslash")]
    [InlineData("   ", "empty")]
    public void Validate_ReportsOtherMistakes(string source, string expectedFragment)
    {
        IReadOnlyList<ElementDiagnostic> errors = LatexElementCore.ValidateSource(source);
        Assert.Contains(errors, e => e.Message.Contains(expectedFragment, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("$$x^2$$", "x^2", true)]
    [InlineData(@"\[ x \]", "x", true)]
    [InlineData(@"\(y\)", "y", false)]
    [InlineData("$z$", "z", false)]
    [InlineData("plain", "plain", null)]
    public void StripDelimiters_RemovesOnePairAndReportsTheMode(string input, string body, bool? display)
    {
        (string actualBody, bool? actualDisplay) = LatexElementCore.StripDelimiters(input);
        Assert.Equal(body, actualBody);
        Assert.Equal(display, actualDisplay);
    }

    [Fact]
    public void SetSource_UsesPastedDelimitersToPickTheMode()
    {
        LatexElementCore core = new();
        core.SetSource("$a+b$");
        Assert.Equal("a+b", core.Source);
        Assert.False(core.IsDisplayMode);

        core.SetSource("c");
        Assert.False(core.IsDisplayMode);
        core.ToggleDisplayMode();
        Assert.True(core.IsDisplayMode);
    }

    [Fact]
    public void CopyFormats_FollowTheDisplayMode()
    {
        LatexElementCore core = new(new LatexElementData { Source = @"\sum_i x_i", IsDisplayMode = true });
        Assert.Equal("\\[\n\\sum_i x_i\n\\]", core.ToLatex());
        Assert.Equal("## Sum\n\n$$\n\\sum_i x_i\n$$", core.ToMarkdown("Sum"));
        Assert.Equal(@"\sum_i x_i", core.ToPlainText());

        core.SetDisplayMode(false);
        Assert.Equal(@"\(\sum_i x_i\)", core.ToLatex());
        Assert.Equal(@"$\sum_i x_i$", core.ToMarkdown(string.Empty));
    }

    [Fact]
    public void SaveLoad_RoundTrips_AndLegacyTextLoadsAsFormula()
    {
        LatexElementCore core = new();
        core.SetSource(@"\alpha");
        core.SetDisplayMode(false);
        core.SetFontSize(500);
        LatexElementCore reloaded = LatexElementCore.Load(core.Save());
        Assert.Equal(@"\alpha", reloaded.Source);
        Assert.False(reloaded.IsDisplayMode);
        Assert.Equal(LatexElementCore.MaxFontSize, reloaded.Data.FontSize);

        LatexElementCore legacy = LatexElementCore.Load(@"$$E=mc^2$$");
        Assert.Equal("E=mc^2", legacy.Source);
        Assert.True(legacy.IsDisplayMode);
    }
}
