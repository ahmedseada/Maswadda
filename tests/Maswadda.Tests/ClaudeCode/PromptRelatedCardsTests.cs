using System.Diagnostics;
using Maswadda.Ai.Idrak;
using Maswadda.App.ClaudeCode;
using Maswadda.App.Elements;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.ClaudeCode;

/// <summary>The related cards offered in "Send to Claude Code…": which, with what text, and that only ticked ones go in.</summary>
[Trait("Category", "ClaudeCode")]
public sealed class PromptRelatedCardsTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaPromptCards_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task OffersTheClosestCards_WithTheirFullText_WithoutTheSentOnes_AndNeverASecret()
    {
        await using ServiceProvider sp = await StartAsync(idrak: false);
        Board pad = await PadAsync(sp, "Finance");
        CanvasItem sent = Card(pad, "Task", "Fix the tax");
        CanvasItem rules = Card(pad, "Tax rules", "VAT is 14 %.\nCoupons come off first.");
        CanvasItem code = Card(pad, "Rate", "const vat = 0.14;", CanvasItemType.Code, "typescript");
        CanvasItem secret = Card(pad, "Tax portal", "hunter2", CanvasItemType.Secret);
        CanvasItem gone = Card(pad, "Gone", "deleted"); // in the index, but no longer stored
        await sp.GetRequiredService<ICanvasItemRepository>().SaveBatchAsync([sent, rules, code, secret]);
        var port = new FakeRelated(sent, secret, rules, gone, code);

        RelatedCardOffers found = await Finder(sp, port).FindAsync("Fix the tax", new HashSet<Guid> { sent.Id });

        Assert.Equal(RelatedCardFinder.MaxResults + 1, port.Top); // room for the sent card, which is the closest of all
        Assert.Equal(["Tax rules", "Rate"], found.Cards.Select(c => c.Title));
        Assert.Equal("### Tax rules\n\nVAT is 14 %.\nCoupons come off first.", found.Cards[0].Text.ReplaceLineEndings("\n"));
        Assert.Contains("```typescript\nconst vat = 0.14;\n```", found.Cards[1].Text.ReplaceLineEndings("\n"));
        Assert.Equal("Finance", found.Cards[0].Detail);
        Assert.Null(found.Message);
    }

    [Fact]
    public async Task WhenCardsCannotBeCompared_ItSaysWhy_AndWhenNoneIsCloseItSaysSo()
    {
        await using ServiceProvider sp = await StartAsync(idrak: false);

        RelatedCardOffers off = await Finder(sp, new FakeRelated { Unavailable = "Search by meaning is off." }).FindAsync("x", new HashSet<Guid>());
        RelatedCardOffers none = await Finder(sp, new FakeRelated()).FindAsync("x", new HashSet<Guid>());

        Assert.Equal("Search by meaning is off.", off.Message);
        Assert.Contains("No other card", none.Message);
        Assert.Empty(off.Cards.Concat(none.Cards));
    }

    [Fact]
    public async Task InTheDialog_ACardGoesInOnlyWhileTicked_UnderItsHeading_AfterTheFiles()
    {
        await using ServiceProvider sp = await StartAsync(idrak: false);
        Board pad = await PadAsync(sp, "Finance");
        CanvasItem rules = Card(pad, "Tax rules", "VAT is 14 %.");
        await sp.GetRequiredService<ICanvasItemRepository>().SaveAsync(rules);
        using var terminals = new TerminalSessionService(
            new ShellProfileCatalog(new ClaudeReviewLauncherTests.PowerShellOnlyEnvironment()), new ClaudeReviewLauncherTests.ScriptedPtyFactory(), _ => null);
        var clipboard = new FakeClipboardPort();
        var vm = new SendToClaudeCodeViewModel(
            new CardPrompt("Fix the tax", 1, 0, 0), [_root], new ClaudeCodeReviewLauncher(terminals, () => null, ClaudeReviewLauncherTests.Fast), terminals, clipboard,
            new RecordingNotificationCenter(), new InMemorySettingsService(), _ => { }, cardFinder: Finder(sp, new FakeRelated(rules)));
        vm.Start();
        for (int i = 0; i < 500 && vm.CardsStatus is not null; i++)
        {
            await Task.Delay(20);
        }

        PromptAddition card = Assert.Single(vm.Cards);
        Assert.False(card.IsTicked);
        vm.CopyCommand.Execute(null);
        Assert.Equal("Fix the tax", clipboard.LastSetText);

        card.IsTicked = true;
        vm.CopyCommand.Execute(null);
        Assert.Equal($"Fix the tax\n\n{PromptAdditions.CardsHeading}\n\n### Tax rules\n\nVAT is 14 %.", clipboard.LastSetText);
        vm.Stop();
    }

    // ------------------------------------------------------------------ the real embedding model

    private static readonly (string Key, string Title, string Text)[] Cards =
    [
        ("tax", "Tax rules", "VAT is 14 percent. A coupon comes off before the tax is added to the invoice."),
        ("login", "Sign-in policy", "After five wrong passwords the account is locked for 15 minutes."),
        ("shipping", "Delivery zones", "Shipping to the Gulf costs double; orders above 2000 are delivered free."),
        ("dark", "Colours", "Dark theme: background #111, text #EEE, buttons need a visible border."),
        ("backup", "Backups", "Copy the database every night to the second server and keep 14 days."),
        ("search", "Product search", "Typing in the search box should suggest products after three letters."),
        ("tax-ar", "قواعد الضريبة", "الضريبة ١٤ في المئة وتحسب بعد خصم الكوبون من الفاتورة."),
        ("release-ar", "خطوات الإصدار", "بناء المثبت وتوقيعه ثم كتابة ملاحظات الإصدار ونشره في المتجر."),
        ("-", "Birthday gift", "Yasmin likes puzzles and watercolours."),
        ("-", "Lentil soup", "Red lentils, onion, cumin and lemon. Simmer for 25 minutes."),
        ("-", "Office move", "Bring your monitor on Thursday, the desk plan is on the wall."),
        ("-", "تمارين الركبة", "تمارين العلاج الطبيعي كل صباح ثلاث مجموعات.")
    ];

    private static readonly (string Task, string[] Right)[] Tasks =
    [
        ("The invoice total is wrong when a discount coupon is used", ["tax", "tax-ar"]),
        ("Block an account after too many failed logins", ["login"]),
        ("Add delivery prices for Saudi Arabia", ["shipping"]),
        ("Buttons are hard to see in dark mode", ["dark"]),
        ("Write a script that dumps PostgreSQL daily", ["backup"]),
        ("Show suggestions while the customer types a product name", ["search"]),
        ("Prepare the installer for the new version", ["release-ar"]),
        ("أصلح حساب الضريبة على الفاتورة بعد الخصم", ["tax", "tax-ar"]),
        ("اقفل الحساب بعد محاولات دخول فاشلة كثيرة", ["login"]),
        ("أضف أسعار الشحن لدول الخليج", ["shipping"]),
        ("اكتب سكربت لنسخ قاعدة البيانات كل ليلة", ["backup"]),
        ("جهز المثبت للإصدار الجديد", ["release-ar"]),
        ("Rename the Clock class", []), // nothing fits
    ];

    /// <summary>Opt-in: MASWADDA_REAL_MODELS_DIR is a folder with an embedding model, whichever is installed.</summary>
    [Fact]
    public async Task WithTheRealModel_TheRightCardIsUsuallyOffered()
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is not { Length: > 0 } models)
        {
            return;
        }

        await using ServiceProvider sp = await StartAsync(idrak: true, models);
        Board pad = await PadAsync(sp, "Shop");
        await sp.GetRequiredService<ICanvasItemRepository>().SaveBatchAsync([.. Cards.Select(c => Card(pad, c.Title, c.Text)), Card(pad, "Tax portal", "VAT tax invoice", CanvasItemType.Secret)]);
        RelatedCardFinder finder = Finder(sp, sp.GetRequiredService<IRelatedCardsPort>());
        int offered = 0;
        int first = 0;
        int wrong = 0;
        var times = new List<long>();
        foreach ((string task, string[] right) in Tasks)
        {
            var watch = Stopwatch.StartNew();
            RelatedCardOffers found = await finder.FindAsync(task, new HashSet<Guid>());
            times.Add(watch.ElapsedMilliseconds);
            string[] keys = [.. found.Cards.Select(c => Cards.Single(k => k.Title == c.Title).Key)];
            offered += keys.Any(right.Contains) ? 1 : 0;
            first += keys.Length > 0 && right.Contains(keys[0]) ? 1 : 0;
            wrong += keys.Count(k => !right.Contains(k));
            output.WriteLine($"{(keys.Any(right.Contains) || (right.Length == 0 && keys.Length == 0) ? "right" : "MISS ")} [{string.Join(", ", keys)}] {task}");
        }

        int withAnswer = Tasks.Count(t => t.Right.Length > 0);
        output.WriteLine($"offered {offered}/{withAnswer}, first {first}/{withAnswer}, other cards offered {wrong}; first search {times[0]} ms, then {times.Skip(1).Average():0} ms");
        Assert.True(offered >= withAnswer * 2 / 3);
    }

    // ------------------------------------------------------------------ helpers

    private async Task<ServiceProvider> StartAsync(bool idrak, string? models = null)
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        if (idrak)
        {
            services.AddMaswaddaIdrakAi();
        }

        ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        if (models is not null)
        {
            await sp.GetRequiredService<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models });
        }

        return sp;
    }

    private static Task<Board> PadAsync(ServiceProvider sp, string name) => sp.GetRequiredService<BoardWorkspaceService>().CreateBoardAsync(name);

    private static RelatedCardFinder Finder(ServiceProvider sp, IRelatedCardsPort port) =>
        new(port, sp.GetRequiredService<ICanvasItemRepository>(), sp.GetRequiredService<IBoardRepository>(), new ElementPlainTextPort(ElementRegistry.Default));

    private static CanvasItem Card(Board pad, string title, string text, CanvasItemType type = CanvasItemType.Text, string? language = null) =>
        CanvasItem.Create(pad.Id, type, title, CanvasRect.Create(0, 0, 200, 100), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: text, codeLanguage: language);

    private sealed class FakeRelated(params CanvasItem[] cards) : IRelatedCardsPort
    {
        public string? Unavailable { get; init; }

        public int Top { get; private set; }

        public Task<RelatedCardsResult> FindForTextAsync(string text, int top = 5, Guid? boardId = null, CancellationToken ct = default)
        {
            Top = top;
            return Task.FromResult(new RelatedCardsResult(
                [.. cards.Take(top).Select(c => new RelatedCard(c.BoardId, c.Id, CanvasItemType.Text, c.Title, "…", 0.9))],
                Unavailable is null ? RelatedCardsState.Compared : RelatedCardsState.Unavailable, Unavailable));
        }

        public Task<RelatedCardsResult> FindForCardAsync(Guid itemId, int top = 5, Guid? boardId = null, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<RelatedPairsResult> FindPairsAsync(Guid boardId, int top = 20, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
