using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>What each line of a Calc card answers.</summary>
public sealed class CalcSheetTests
{
    [Theory]
    [InlineData("1200", "1,200")]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("(1 + 2) * 3", "9")]
    [InlineData("7 - 2 - 1", "4")]
    [InlineData("100 / 5 / 2", "10")]
    [InlineData("2 ^ 10", "1,024")]
    [InlineData("2 ^ 3 ^ 2", "512")]
    [InlineData("-2 ^ 2", "-4")]
    [InlineData("(-2) ^ 2", "4")]
    [InlineData("2 ^ -1", "0.5")]
    [InlineData("9 ^ 0.5", "3")]
    [InlineData("0.99 ^ 2000000000", "0")]
    [InlineData("0.1 + 0.2", "0.3")]
    [InlineData("1 / 3 * 3", "1")]
    [InlineData("10 / 4", "2.5")]
    [InlineData("--5", "5")]
    [InlineData("3 * -2", "-6")]
    [InlineData(".5 + .5", "1")]
    [InlineData("1,200,000.50 * 2", "2,400,001")]
    [InlineData("5 + 5 =", "10")]
    [InlineData("0.000000000001", "0.000000000001")]
    [InlineData("79228162514264337593543950335", "79,228,162,514,264,337,593,543,950,335")]
    // percent as people expect
    [InlineData("200 + 10%", "220")]
    [InlineData("200 - 10%", "180")]
    [InlineData("200 * 10%", "20")]
    [InlineData("20 / 10%", "200")]
    [InlineData("14%", "14%")]
    [InlineData("5% + 2.5%", "7.5%")]
    [InlineData("100 + 10% + 10%", "121")]
    [InlineData("(100 + 50) + 10%", "165")]
    [InlineData("-10%", "-10%")]
    // Arabic and Persian digits and signs
    [InlineData("١٢٠٠ + ٣٠٠", "1,500")]
    [InlineData("٢٠٠ + ١٠٪", "220")]
    [InlineData("١٬٢٠٠٫٥ × ٢", "2,401")]
    [InlineData("۱۲ ÷ ۴ − ۱", "2")]
    // comments
    [InlineData("12 * 3 # three boxes", "36")]
    [InlineData("12 * 3 // three boxes", "36")]
    public void ACalculation_HasItsAnswer(string line, string answer)
    {
        CalcLine result = Assert.Single(CalcSheet.Compute(line));
        Assert.Equal((CalcLineKind.Answer, answer, answer.Replace(",", string.Empty, StringComparison.Ordinal)), (result.Kind, result.Shown, result.Plain));
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("Groceries")]
    [InlineData("Rent for March")]
    [InlineData("5 apples and 3 pears")]
    [InlineData("1. Buy milk")]
    [InlineData("1) Buy milk")]
    [InlineData("- milk")]
    [InlineData("- 2 eggs")]
    [InlineData("Mon - Fri")]
    [InlineData("Meeting at 10:30")]
    [InlineData("2026-12-26")]
    [InlineData("https://example.com/a?b=1")]
    [InlineData("a@b.com")]
    [InlineData("# 5 + 5")]
    [InlineData("// 5 + 5")]
    [InlineData("note = call him back")]
    [InlineData("المصروفات الشهرية")]
    [InlineData("C++ is fun")]
    [InlineData("😀 5 + 5")]
    public void ALineThatIsText_ShowsNothing(string line) => Assert.Equal(CalcLineKind.Text, Assert.Single(CalcSheet.Compute(line)).Kind);

    [Theory]
    [InlineData("5 +", "not finished")]
    [InlineData("(5 + 2", "not finished")]
    [InlineData("price =", "not finished")]
    [InlineData("5 * / 2", "not finished")]
    [InlineData("5 + 2)", "one ) too many")]
    [InlineData("rate * 2", "rate is not known")]
    [InlineData("5 / 0", "divided by 0")]
    [InlineData("0 ^ -1", "divided by 0")]
    [InlineData("(-8) ^ 0.5", "no real number")]
    [InlineData("10 ^ 40", "too large")]
    [InlineData("10 ^ 0.5 ^ -8", "too large")]
    [InlineData("79228162514264337593543950335 + 1", "too large")]
    [InlineData("99999999999999999999999999999999", "too large")]
    [InlineData("1,5 + 2", "a decimal needs a point: 1.5")]
    [InlineData("unit price = 5", "a name is one word")]
    [InlineData("{{gone}} * 2", "gone has no number")]
    public void AnUnfinishedOrImpossibleLine_HasAQuietHint(string line, string hint)
    {
        CalcLine result = Assert.Single(CalcSheet.Compute(line));
        Assert.Equal((CalcLineKind.Hint, hint, string.Empty), (result.Kind, result.Shown, result.Plain));
    }

    [Fact]
    public void Names_AreUsedByLaterLines_AndTheTotalAddsTheLinesAbove()
    {
        const string Sheet = """
            Shop
            price = 1200
            tax = 14%
            price * tax
            PRICE + tax   # with tax

            total
            half = total / 2
            sum
            """;
        Assert.Equal(["", "1,200", "14%", "168", "1,368", "", "2,736", "1,368", "4,104"], Shown(Sheet));
    }

    [Fact]
    public void ArabicNames_AndTheArabicWordForTotal_Work() =>
        Assert.Equal(["1,200", "168", "1,368", "1,368"], Shown("السعر = ١٢٠٠\nالضريبة = السعر × ١٤٪\nالمجموع\nالنهائي = المجموع"));

    [Fact]
    public void ANameOfTheUser_WinsOverTheWordTotal() => Assert.Equal(["5", "10", "5"], Shown("total = 5\n10\ntotal"));

    [Fact]
    public void ANameThatHasNoAnswerNow_IsNotUsedWithItsOldOne() =>
        Assert.Equal(["5", "not finished", "a is not known"], Shown("a = 5\na = 5 +\na * 2"));

    [Fact]
    public void Variables_AreValuesOfTheirOwn()
    {
        string? Value(string name) => name switch { "rate" => "14%", "base" => "١٠٠ + 20", "note" => "hello there", _ => null };
        Assert.Equal(["114", "240", "note has no number", "120"],
            CalcSheet.Compute("100 + {{rate}}\n{{ base }} * 2\n{{note}} + 1\nx = {{base}}", Value).Select(r => r.Shown));
    }

    [Fact]
    public void DeepNesting_AndVeryLongLines_EndQuietly()
    {
        Assert.Equal("too many levels", Assert.Single(CalcSheet.Compute(new string('(', 900) + "1" + new string(')', 900))).Shown);
        Assert.Equal("too many levels", Assert.Single(CalcSheet.Compute(string.Join('^', Enumerable.Repeat("1", 900)))).Shown);
        Assert.Equal(CalcLineKind.Text, Assert.Single(CalcSheet.Compute("1" + string.Concat(Enumerable.Repeat(" + 1", 1000)))).Kind);
    }

    [Fact]
    public void ACopyWithAnswers_LeavesPlainNumbersAlone() =>
        Assert.Equal(
            string.Join(Environment.NewLine, "Shop", "1200", "price = 5 * 2  = 10", "5 + 5  = 10"),
            CalcSheet.WithAnswers("Shop\n1200\nprice = 5 * 2\n5 + 5 =", CalcSheet.Compute("Shop\n1200\nprice = 5 * 2\n5 + 5 =")));

    private static IEnumerable<string> Shown(string sheet) => CalcSheet.Compute(sheet.ReplaceLineEndings("\n")).Select(r => r.Shown);
}
