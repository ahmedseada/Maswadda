using System.Windows.Documents;
using Maswadda.App.Elements;
using Maswadda.App.MyWeek;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.MyWeek;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Tests.CanvasIntelligence;
using Maswadda.Tests.TestDoubles;
using Maswadda.Tests.WritingHelp;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.MyWeek;

/// <summary>O10: the lists come from the cards by date; the model writes only the text above them.</summary>
public sealed class MyWeekTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Report_CollectsOnlyTheLastSevenDays_AndNeverASecret()
    {
        using var f = new CardGraphFixture();
        Board work = await f.AddBoardAsync("Work");
        Board home = await f.AddBoardAsync("Home");
        await f.AddCardAsync(work.Id, "Old note", "from last month");
        await f.AddCardAsync(work.Id, "Old list", "[ ] Old open task\n[x] Old done task", CanvasItemType.TaskList);
        CanvasItem touched = await f.AddCardAsync(work.Id, "Plan", "written earlier");
        f.Clock.Advance(TimeSpan.FromDays(20));
        touched.UpdateText("changed today", f.Clock.UtcNow);
        await f.Items.SaveAsync(touched);
        CanvasItem list = await f.AddCardAsync(work.Id, "Release", "[x] Write the notes\n[ ] Sign the installer", CanvasItemType.TaskList);
        CanvasItem task = await f.AddCardAsync(home.Id, "Pay the bill", "at the bank", configure: i => i.SetTask(true, f.Clock.UtcNow));
        CanvasItem said = await f.AddCardAsync(work.Id, "Decision: ship on Thursday", "after the tests");
        CanvasItem tagged = await f.AddCardAsync(home.Id, "New sofa", "the grey one", configure: i =>
        {
            i.SetAccentColor(CardClassificationResult.DecisionColorHex, f.Clock.UtcNow);
            i.SetBorderColor(CardClassificationResult.DecisionColorHex, f.Clock.UtcNow);
        });
        CanvasItem arabic = await f.AddCardAsync(home.Id, "اجتماع", "قرار: نبدأ يوم الأحد");
        await f.AddCardAsync(home.Id, "Wifi", "hunter2", CanvasItemType.Secret);
        await f.AddCardAsync(home.Id, "My week: 1 Dec – 8 Dec", "- old report", CanvasItemType.Code);

        WeekReport report = await Service(f).CollectAsync();

        Assert.Equal(["Write the notes"], report.Finished.Select(e => e.Text));
        Assert.Equal(["Pay the bill", "Sign the installer"], report.Open.Select(e => e.Text).Order());
        Assert.Equal(1, report.OlderOpenTasks);
        Assert.Equal(new[] { said.Id, tagged.Id, arabic.Id }.Order(), report.Decisions.Select(e => e.ItemId).Order());
        Assert.Equal(new[] { touched.Id, list.Id, task.Id }.Order(), report.Changed.Select(e => e.ItemId).Order());
        Assert.False(report.Changed.Single(e => e.ItemId == touched.Id).IsNew);
        Assert.False(report.IsArabic);
        string card = WeekReportText.ToMarkdown(report, null, "note");
        Assert.DoesNotContain("hunter2", card + WeekReportText.ToFacts(report), StringComparison.Ordinal);
        Assert.DoesNotContain("Wifi", card, StringComparison.Ordinal);
        Assert.Contains(CardLink.To(work.Id, said.Id), card, StringComparison.Ordinal);
    }

    [Fact]
    public void Card_LinksEveryLine_AlsoWithBracketsAndArabic_AndIsArabicForArabicCards()
    {
        Guid pad = Guid.NewGuid(), a = Guid.NewGuid(), b = Guid.NewGuid();
        var report = new WeekReport(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(7), [], [new(pad, "عمل", a, "إرسال [التقرير] إلى المدير")], [],
            [new(pad, "عمل", a, "قائمة المهام"), new(pad, "عمل", b, "خطة الإطلاق")], 2);
        string markdown = WeekReportText.ToMarkdown(report, "أسبوع جيد.", null);

        Assert.StartsWith("أسبوعي:", WeekReportText.TitleOf(report), StringComparison.Ordinal);
        Assert.StartsWith("أسبوع جيد.", markdown, StringComparison.Ordinal);
        Assert.Contains("مهام اكتملت", markdown, StringComparison.Ordinal);
        (string Text, string Address)[] links = Links(markdown);
        Assert.Equal(["إرسال [التقرير] إلى المدير", "قائمة المهام", "خطة الإطلاق"], links.Select(l => l.Text));
        Assert.Equal(3, links.Length);
        Assert.True(CardLink.TryParse(CardLink.To(pad, b), out Guid board, out Guid card));
        Assert.Equal((pad, b), (board, card));
        Assert.False(CardLink.TryParse("https://example.com/board/1/card/2", out _, out _));
    }

    [Fact]
    public async Task Accepted_ItIsOneCardOnTheOpenPad_InOneUndoStep()
    {
        var dialogs = new ScriptedDialogs(accept: true);
        await using PadWorkspaceHarness h = await StartAsync(dialogs);
        var model = new Summary(AiResult<string>.Ok("You wrote one plan."));

        await Week(h, dialogs, model).CreateAsync();

        CanvasItemViewModel card = Assert.Single(h.Board.Items, i => i.ItemType == CanvasItemType.Code);
        Assert.StartsWith("My week:", card.Title, StringComparison.Ordinal);
        Assert.StartsWith("You wrote one plan.", card.TextContent, StringComparison.Ordinal);
        Assert.Equal("markdown", card.Model.CodeLanguage);
        Assert.Contains("maswadda://board/", card.TextContent, StringComparison.Ordinal);
        Assert.Contains("Plan", model.Facts, StringComparison.Ordinal);
        Assert.Contains("You wrote one plan.", Assert.Single(dialogs.Asked).Message, StringComparison.Ordinal);
        await h.Board.UndoAsync();
        Assert.DoesNotContain(h.Board.Items, i => i.ItemType == CanvasItemType.Code);
    }

    [Fact]
    public async Task WithoutAModel_OrWhenItFails_TheListsStillWork_AndTheCardSaysSo()
    {
        var dialogs = new ScriptedDialogs(accept: true);
        await using PadWorkspaceHarness h = await StartAsync(dialogs);

        await Week(h, dialogs, new Summary(AiResult<string>.NotConfigured("Download a chat model in Settings."))).CreateAsync();
        await Week(h, dialogs, new Summary(AiResult<string>.Fail("The model returned an empty summary."))).CreateAsync();
        await h.Settings.SaveAsync(h.Settings.Current with { EnableAiFeatures = false });
        var unused = new Summary(null);
        await Week(h, dialogs, unused).CreateAsync();

        string[] cards = [.. h.Board.Items.Where(i => i.ItemType == CanvasItemType.Code).Select(i => i.TextContent!)];
        Assert.Equal(3, cards.Length);
        Assert.Contains(cards, c => c.Contains("needs a chat model", StringComparison.Ordinal) && c.Contains("Download a chat model", StringComparison.Ordinal));
        Assert.Contains(cards, c => c.Contains("was not written", StringComparison.Ordinal));
        Assert.All(cards, c => Assert.Contains("[Plan", c, StringComparison.Ordinal));
        Assert.Null(unused.Facts); // AI is off: the model is not asked
    }

    [Fact]
    public async Task Discarded_Cancelled_OrAnEmptyWeek_AddsNothing()
    {
        var dialogs = new ScriptedDialogs(accept: false);
        await using PadWorkspaceHarness h = await StartAsync(dialogs);

        await Week(h, dialogs, new Summary(AiResult<string>.Ok("Text."))).CreateAsync();
        Assert.Single(dialogs.Asked);
        var model = new Summary(null);
        Task running = Week(h, dialogs, model).CreateAsync();
        await model.Started.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(h.Board.AnswerPreviews.Items).CancelCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(dialogs.Asked);
        Assert.False(h.Board.CanUndo);

        h.Clock.Advance(TimeSpan.FromDays(30));
        var messages = new RecordedMessages();
        await Week(h, dialogs, new Summary(AiResult<string>.Ok("Text.")), messages).CreateAsync();
        Assert.Contains("No card changed", Assert.Single(messages.Texts), StringComparison.Ordinal);
        Assert.Single(h.Board.Items);
    }

    [Fact]
    public async Task WithoutAModel_TheAdapterSaysHowToFixIt()
    {
        await using IdrakServices idrak = await IdrakServices.CreateAsync(models: null);
        Assert.Equal(AiCapabilityStatus.NotConfigured, (await idrak.Get<IWeekSummaryPort>().SummarizeAsync("Tasks finished (1):\n- Plan", arabic: false)).Status);
    }

    /// <summary>Opt-in: what real chat models write about a made-up week.</summary>
    [Theory]
    [Trait("Category", "RealModels")]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    public async Task RealModel_SummarizesAWeek(string modelName)
    {
        if (IdrakServices.RealModels is not { } models)
        {
            return;
        }

        await using IdrakServices idrak = await IdrakServices.CreateAsync(models);
        if (!await idrak.UseChatModelAsync(modelName, output))
        {
            return;
        }

        WeekReport english = Made("Release",
            ["Decision: ship version 3.2 on Thursday"], ["Fix the coupon crash", "Write the release notes"], ["Sign the installer", "Tell the support team"], ["Customer interviews: shop owners want a daily sales summary"]);
        WeekReport arabic = Made("الإصدار",
            ["قرار: ننشر الإصدار يوم الخميس"], ["إصلاح عطل صفحة الدفع", "كتابة ملاحظات الإصدار"], ["توقيع المثبت", "إبلاغ فريق الدعم"], ["مقابلات أصحاب المتاجر: يريدون ملخصا يوميا للمبيعات"]);
        foreach (WeekReport report in new[] { english, arabic })
        {
            AiResult<string> summary = await idrak.Get<IWeekSummaryPort>().SummarizeAsync(WeekReportText.ToFacts(report), report.IsArabic);

            Assert.True(summary.IsSuccess, summary.Message);
            output.WriteLine($"{modelName}: {summary.Value}\n");
            Assert.Equal(report.IsArabic, ScriptDriftGuard.IsPrimarilyArabic(summary.Value));
        }

        static WeekReport Made(string pad, string[] decisions, string[] finished, string[] open, string[] changed)
        {
            return new WeekReport(DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(7), List(decisions), List(finished), List(open), List(changed), 0);

            IReadOnlyList<WeekEntry> List(string[] texts) => [.. texts.Select(t => new WeekEntry(Guid.NewGuid(), pad, Guid.NewGuid(), t))];
        }
    }

    private static WeekReportService Service(CardGraphFixture f) => new(f.Boards, f.Items, f.Clock, DefaultCardPlainTextProvider.Instance);

    private static async Task<PadWorkspaceHarness> StartAsync(IDialogService dialogs)
    {
        PadWorkspaceHarness h = await WritingHelpFixture.PadAsync(dialogs);
        await WritingHelpFixture.CardAsync(h, "Ship the release", "Plan");
        return h;
    }

    private static MyWeekViewModel Week(PadWorkspaceHarness h, IDialogService dialogs, IWeekSummaryPort model, INotificationCenter? messages = null) =>
        new(h.Board, new WeekReportService(h.Boards, h.Items, h.Clock, DefaultCardPlainTextProvider.Instance), model, dialogs, h.Bus, messages ?? h.Main.Notifications, h.Settings);

    /// <summary>The links of the rendered card: its text and address.</summary>
    private static (string Text, string Address)[] Links(string markdown)
    {
        (string, string)[] links = [];
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                FlowDocument document = MarkdownFlowDocumentBuilder.Build(markdown);
                links = [.. document.Blocks.OfType<List>().SelectMany(l => l.ListItems).SelectMany(i => i.Blocks.OfType<Paragraph>())
                    .SelectMany(p => p.Inlines.OfType<Hyperlink>()).Select(l => (new TextRange(l.ContentStart, l.ContentEnd).Text.TrimStart('•', '\t'), l.ToolTip?.ToString() ?? string.Empty))];
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
        return links;
    }

    private sealed class Summary(AiResult<string>? answer) : IWeekSummaryPort
    {
        public string? Facts { get; private set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<AiResult<string>> SummarizeAsync(string facts, bool arabic, IProgress<string>? preview = null, CancellationToken ct = default)
        {
            Facts = facts;
            Started.TrySetResult();
            if (answer is null)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return answer!;
        }
    }
}
