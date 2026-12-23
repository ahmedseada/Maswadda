using Maswadda.Application.Giphy;
using Maswadda.Application.Ports;
using Xunit;

namespace Maswadda.Tests.Giphy;

public sealed class GiphySuggestionTests
{
    private const string CardText =
        "Release notes: we finally shipped version 2.0 of the billing service after three weeks of late nights. " +
        "Customer ACME-4411 can now pay invoices online. Party on Friday 🎉";

    private static GiphyFakeSettings AiOn()
    {
        var settings = new GiphyFakeSettings();
        settings.SaveAsync(settings.Current with { EnableAiFeatures = true, EnableSmartSummariesAndRewrite = true }).GetAwaiter().GetResult();
        return settings;
    }

    [Fact]
    public void Parser_ReadsTheRequestedTwoLineFormat()
    {
        bool ok = GiphySuggestionParser.TryParse("PHRASES: Victory Dance | \"finally shipped\" | party time\nMOOD: Celebrating.", out GiphySuggestion? s);

        Assert.True(ok);
        Assert.Equal(["victory dance", "finally shipped", "party time"], s!.Phrases);
        Assert.Equal("celebrating", s.Mood);
        Assert.True(s.FromModel);
    }

    [Fact]
    public void Parser_AcceptsBulletListsFromSmallModels_AndDropsLongSentences()
    {
        string reply = "Sure! Here are some ideas:\n1. high five\n- mic drop\n* this is a whole sentence that is far too long to be a search phrase\nMood: proud";

        Assert.True(GiphySuggestionParser.TryParse(reply, out GiphySuggestion? s));
        Assert.Equal(["high five", "mic drop"], s!.Phrases.Take(2));
        Assert.DoesNotContain(s.Phrases, p => p.Contains("whole sentence"));
        Assert.All(s.Phrases, p => Assert.True(p.Split(' ').Length <= GiphySuggestionParser.MaxWordsPerPhrase));
        Assert.Equal("proud", s.Mood);
    }

    [Fact]
    public void Parser_RejectsEmptyOrUnusableReplies()
    {
        Assert.False(GiphySuggestionParser.TryParse("", out _));
        Assert.False(GiphySuggestionParser.TryParse("PHRASES: " + string.Join(' ', Enumerable.Repeat("word", 12)), out _));
    }

    [Fact]
    public async Task Model_SuggestionIsUsed_AndOnlyTheLocalModelSeesTheCardText()
    {
        var assistant = new FakeTextAssistant(AiResult<string>.Ok("PHRASES: shipped it | celebration | finally\nMOOD: relieved"));
        var service = new GiphySuggestionService(assistant, AiOn());

        GiphySuggestion s = await service.SuggestAsync([CardText]);

        Assert.True(s.FromModel);
        Assert.Equal(GiphySuggestionService.ModelNotice, s.Notice);
        Assert.Equal(["shipped it", "celebration", "finally"], s.Phrases);
        Assert.Equal("relieved", s.Mood);
        (string text, string instruction) = Assert.Single(assistant.Calls);
        Assert.Contains("billing service", text);
        Assert.Contains("PHRASES:", instruction);
        Assert.All(s.Phrases, p => Assert.DoesNotContain("ACME", p, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task NoModelInstalled_FallsBackToKeywords_AndSaysWhy()
    {
        var assistant = new FakeTextAssistant(AiResult<string>.NotConfigured("Idrak (no local chat/text model found)"));
        var service = new GiphySuggestionService(assistant, AiOn());

        GiphySuggestion s = await service.SuggestAsync([CardText]);

        Assert.False(s.FromModel);
        Assert.Equal(GiphySuggestionService.NoModelNotice, s.Notice);
        Assert.Equal("celebrating", s.Mood);
        Assert.Contains("celebration", s.Phrases);
        Assert.InRange(s.Phrases.Count, 2, 3);
        Assert.All(s.Phrases, p => Assert.True(p.Length <= GiphySuggestionParser.MaxPhraseLength));
    }

    [Fact]
    public async Task AiOff_DoesNotRunTheModel()
    {
        var assistant = new FakeTextAssistant(AiResult<string>.Ok("PHRASES: x"));
        var service = new GiphySuggestionService(assistant, new GiphyFakeSettings());

        GiphySuggestion s = await service.SuggestAsync([CardText]);

        Assert.Empty(assistant.Calls);
        Assert.False(s.FromModel);
        Assert.Equal(GiphySuggestionService.AiOffNotice, s.Notice);
        Assert.False(service.IsModelEnabled);
    }

    [Fact]
    public async Task UnusableModelReply_FallsBackToKeywords()
    {
        var assistant = new FakeTextAssistant(AiResult<string>.Ok("   "));
        var service = new GiphySuggestionService(assistant, AiOn());

        GiphySuggestion s = await service.SuggestAsync(["so tired after this monday deadline"]);

        Assert.False(s.FromModel);
        Assert.NotEmpty(s.Phrases);
        Assert.Contains("not usable", s.Notice);
    }

    [Fact]
    public void Keywords_FindMoodAndTopicInEnglish()
    {
        GiphySuggestion s = GiphyKeywordExtractor.Extract("lol that meeting was hilarious 😂 the meeting about budgets");

        Assert.Equal("laughing", s.Mood);
        Assert.Equal("laughing", s.Phrases[0]);
        Assert.Contains(s.Phrases, p => p.Contains("meeting"));
        Assert.DoesNotContain(s.Phrases, p => p is "the" or "that" or "was");
    }

    [Fact]
    public void Keywords_WorkForArabic()
    {
        GiphySuggestion s = GiphyKeywordExtractor.Extract("مبروك على النجاح في المشروع الجديد");

        Assert.Equal("celebrating", s.Mood);
        Assert.Contains("celebration", s.Phrases);
        Assert.DoesNotContain(s.Phrases, p => p == "على" || p == "في");
    }

    [Fact]
    public void Keywords_AlwaysReturnSomething()
    {
        GiphySuggestion s = GiphyKeywordExtractor.Extract("a an the");

        Assert.Equal(["reaction"], s.Phrases);
        Assert.Null(s.Mood);
    }

    [Fact]
    public async Task EmptyInput_AsksForCardsOrText()
    {
        var service = new GiphySuggestionService();

        GiphySuggestion s = await service.SuggestAsync(["  ", ""]);

        Assert.Contains("Select cards", s.Notice);
    }
}
