using Idrak.Audio.Abstractions;
using Maswadda.Ai.Idrak.Voice;
using Xunit;

namespace Maswadda.Tests.Voice;

/// <summary>Numbers reach the voices as words: the MMS voices have no letters for most digits.</summary>
public sealed class SpokenNumbersTests
{
    [Theory]
    [InlineData("eng", "we have 7 cards, 8 pads and 9 tasks", "we have seven cards, eight pads and nine tasks")]
    [InlineData("eng", "12 rooms", "twelve rooms")]
    [InlineData("eng", "on the 12th of april", "on the twelfth of april")]
    [InlineData("eng", "in 2026.", "in two thousand twenty-six .")]
    [InlineData("eng", "it costs 3.75", "it costs three point seven five")]
    [InlineData("eng", "1,250 users", "one thousand two hundred fifty users")]
    [InlineData("eng", "at 10:30", "at ten : thirty")]
    [InlineData("eng", "2-3 days", "two - three days")]
    [InlineData("eng", "it is -4", "it is minus four")]
    [InlineData("eng", "call 0109", "call zero one zero nine")]
    [InlineData("ara", "لدينا 7 بطاقات", "لدينا سبعة بطاقات")]
    [InlineData("ara", "لدينا ٨٩ بطاقة", "لدينا تسعة وثمانون بطاقة")]
    [InlineData("eng", "no numbers", "no numbers")]
    public void Numbers_AreWrittenInTheVoicesLanguage(string language, string text, string expected) =>
        Assert.Equal(expected, TextPhonemizers.Collapse(new SpokenNumbers().Phonemize(SpokenNumbers.KeepDecimals(text), language)));
}
