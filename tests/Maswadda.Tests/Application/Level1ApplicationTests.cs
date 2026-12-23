using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Xunit;

namespace Maswadda.Tests.Application;

[Trait("Category", "Application")]
public sealed class Level1ApplicationTests
{
    [Fact]
    public void ScriptDriftGuard_AllowsMatchingArabicAndEnglishWithCodeBlocks()
    {
        string arabicNote = "هذا شرح مبسط للدالة التالية:\n```csharp\npublic int Add(int a, int b) => a + b;\n```";
        ScriptDriftReport arabicReport = ScriptDriftGuard.CheckDrift(arabicNote, "اشرح الدالة بالعربية");
        Assert.False(arabicReport.HasUnexpectedDrift);

        string englishNote = "Here is the implementation summary using `Console.WriteLine`.";
        ScriptDriftReport englishReport = ScriptDriftGuard.CheckDrift(englishNote, "Summarize this note in English.");
        Assert.False(englishReport.HasUnexpectedDrift);
    }

    [Fact]
    public void ScriptDriftGuard_DetectsUnexpectedCjkAndForeignScriptDrift()
    {
        string cjkDrift = "هذا ملخص للملاحظة التالية 中文测试字符 التي تحتوي على رموز غير متوقعة";
        ScriptDriftReport cjkReport = ScriptDriftGuard.CheckDrift(cjkDrift, "اكتب ملخصاً بالعربية");
        Assert.True(cjkReport.HasUnexpectedDrift);
        Assert.Equal("Han", cjkReport.UnexpectedScript);

        string stripped = ScriptDriftGuard.StripUnexpectedScriptRuns(cjkDrift, cjkReport);
        Assert.DoesNotContain("中文", stripped);
        Assert.Contains("ملخص", stripped);

        string wrongLang = "This reply completely drifted into English prose instead of Arabic.";
        ScriptDriftReport langReport = ScriptDriftGuard.CheckDrift(wrongLang, expectedScript: "Arabic");
        Assert.True(langReport.HasUnexpectedDrift);
        Assert.Equal("Latin", langReport.UnexpectedScript);
    }

    [Fact]
    public void TokenBudgetEstimator_EstimatesArabicAndLatinAndFlagsOverflow()
    {
        TokenBudgetEstimate empty = TokenBudgetEstimator.Estimate([]);
        Assert.Equal(0, empty.TokenCount);
        Assert.False(empty.IsNearLimit);
        Assert.False(empty.IsOverLimit);

        TokenBudgetEstimate normal = TokenBudgetEstimator.Estimate(["مرحبا بكم في مسودة", "Hello Maswadda spatial canvas"]);
        Assert.True(normal.TokenCount > 5);
        Assert.False(normal.IsExactTokenizer);
        Assert.False(normal.IsOverLimit);

        string bigText = new('a', 4000);
        TokenBudgetEstimate overflow = TokenBudgetEstimator.Estimate([bigText], contextLimit: 256);
        Assert.True(overflow.IsNearLimit);
        Assert.True(overflow.IsOverLimit);
    }
}
