using System.Collections.Concurrent;
using System.Text;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Search;
using Maswadda.App.ClaudeCode;
using Maswadda.App.StagedWriting;
using Maswadda.App.Terminal;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.StagedWriting;
using Maswadda.Tests.StagedWriting;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.ClaudeCode;

/// <summary>What "Send to Claude Code…" offers to add to the prompt, and that only ticked things go in, within the length that can be typed.</summary>
[Trait("Category", "ClaudeCode")]
public sealed class PromptAdditionsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("maswadda-prompt").FullName;
    private readonly ProjectFileFinder _finder = new(new IdrakRepoFileList(), new IdrakKeywordSearch());

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // ------------------------------------------------------------------ which files

    [Fact]
    public async Task Finder_FindsDeepFilesAndScreens_ByTheWordsOfTheTask()
    {
        Write("src/main/java/com/shop/billing/tax/InvoiceTotals.java", "class InvoiceTotals {\n  int addShippingFee() { return 1; }\n}");
        Write("ui/Login.xaml", "<Window><PasswordBox/></Window>");
        Write("src/Weather.cs", "class Forecast { }");

        ProjectFileMatches fee = await _finder.FindAsync(_root, "The shipping fee is missing on the invoice");
        ProjectFileMatches login = await _finder.FindAsync(_root, "Make the login window wider for the password");

        Assert.Equal("src/main/java/com/shop/billing/tax/InvoiceTotals.java", Assert.Single(fee.Files).RelativePath);
        Assert.Contains("addShippingFee", fee.Files[0].Symbols);
        Assert.Equal("ui/Login.xaml", Assert.Single(login.Files).RelativePath);
    }

    [Theory]
    [InlineData(".env")]
    [InlineData("config/secrets.json")]
    [InlineData("certs/server.key")]
    [InlineData("node_modules/pay/payment.js")]
    [InlineData("web/node_modules/pay/payment.js")]
    [InlineData("bin/Payment.cs")]
    [InlineData(".claude/worktrees/copy/src/Payment.cs")]
    [InlineData("web/.cache/payment.js")]
    [InlineData("payment.log")]
    public async Task Finder_NeverNamesSecretFiles_BuildOutput_OrToolFolders(string hidden)
    {
        Write(hidden, "class Payment { payment payment payment }");
        Write("src/Payment.cs", "class Payment { }");

        ProjectFileMatches found = await _finder.FindAsync(_root, "fix the payment");

        Assert.Equal(["src/Payment.cs"], found.Files.Select(f => f.RelativePath));
    }

    [Fact]
    public async Task Finder_SaysWhenATaskHasNoWordToSearchFor_AndStillFindsACodeNameInAnArabicTask()
    {
        Write("src/InvoicePrinter.cs", "class InvoicePrinter { }");

        Assert.False((await _finder.FindAsync(_root, "أصلح طباعة الفاتورة")).HasSearchWords);
        Assert.Equal("src/InvoicePrinter.cs", Assert.Single((await _finder.FindAsync(_root, "أصلح الخطأ في InvoicePrinter")).Files).RelativePath);
    }

    [Fact]
    public async Task Finder_OffersAFewFilesOnly()
    {
        for (int i = 0; i < 20; i++)
        {
            Write($"src/Payment{i}.cs", "class Payment { }");
        }

        Assert.Equal(ProjectFileFinder.MaxResults, (await _finder.FindAsync(_root, "payment")).Files.Count);
    }

    // ------------------------------------------------------------------ the dialog

    [Fact]
    public async Task OnlyTickedFiles_GoIntoThePrompt_AsPaths_AndHandEditsStay()
    {
        Write("src/Payment.cs", "class Payment { string Top = \"file text\"; }");
        Write("src/PaymentLog.cs", "class PaymentLog { }");
        using var dialog = new Dialog("Fix the payment", _finder, _root);
        await dialog.ReadyAsync();
        SendToClaudeCodeViewModel vm = dialog.ViewModel;
        Assert.Equal(2, vm.Files.Count);
        Assert.All(vm.Files, f => Assert.False(f.IsTicked));
        Assert.Equal("Fix the payment", dialog.Copied());

        vm.PromptText = "Fix the payment\nand be careful";
        PromptAddition file = vm.Files.Single(f => f.Title == "Payment.cs");
        file.IsTicked = true;
        Assert.Equal("Fix the payment\nand be careful\n\n## Files that may matter\n\n- src/Payment.cs", dialog.Copied());

        vm.PromptText += "!";
        file.IsTicked = false;
        Assert.Equal("Fix the payment\nand be careful!", vm.PromptText);
        Assert.Equal(vm.PromptText, dialog.Copied());
        Assert.False(vm.HasAdditions);
    }

    [Fact]
    public async Task AnotherFolder_TakesTheFilesOfTheOneBeforeAway_AlsoTickedOnes()
    {
        Write("one/Payment.cs", "class Payment { }");
        Write("two/PaymentPage.ts", "class PaymentPage { }");
        using var dialog = new Dialog("Fix the payment", _finder, Path.Combine(_root, "one"));
        await dialog.ReadyAsync();
        dialog.ViewModel.Files.Single().IsTicked = true;
        Assert.Contains("Payment.cs", dialog.Copied());

        dialog.ViewModel.AddFolder(Path.Combine(_root, "two"));
        Assert.Equal("Fix the payment", dialog.Copied());
        await dialog.ReadyAsync();

        Assert.Equal("PaymentPage.ts", Assert.Single(dialog.ViewModel.Files).Title);
    }

    [Fact]
    public async Task ASearchStillRunning_IsDropped_WhenTheFolderChangesOrTheDialogCloses()
    {
        string one = Directory.CreateDirectory(Path.Combine(_root, "one")).FullName;
        string two = Directory.CreateDirectory(Path.Combine(_root, "two")).FullName;
        var files = new SlowFileList(one);
        Write("one/Payment.cs", "class Payment { }");
        Write("two/PaymentPage.ts", "class PaymentPage { }");
        using var dialog = new Dialog("Fix the payment", new ProjectFileFinder(files, new IdrakKeywordSearch()), one);
        dialog.ViewModel.AddFolder(two); // the first folder is still being listed
        await dialog.ReadyAsync();
        files.Go.Set();
        await Task.Delay(150);

        Assert.Equal("PaymentPage.ts", Assert.Single(dialog.ViewModel.Files).Title);
        Assert.Empty(dialog.Notifications.Crashes);
    }

    [Fact]
    public async Task WhatDoesNotFit_IsLeftOutAndNamed_AndThePromptCanStillBeSent()
    {
        Write("src/Payment.cs", "class Payment { }");
        using var dialog = new Dialog("Fix the payment", _finder, _root);
        await dialog.ReadyAsync();
        SendToClaudeCodeViewModel vm = dialog.ViewModel;
        vm.Files.Single().IsTicked = true;
        Assert.Null(vm.NoRoomText);

        vm.PromptText = new string('a', SendToClaudeCodeViewModel.MaxPromptBytes - 20);
        Assert.True(vm.Files.Single().IsLeftOut);
        Assert.Contains("Payment.cs", vm.NoRoomText);
        Assert.Equal(vm.PromptText, dialog.Copied());
        Assert.True(vm.CanSend);

        vm.PromptText = "Fix the payment"; // room again: the tick still stands
        Assert.Null(vm.NoRoomText);
        Assert.EndsWith("- src/Payment.cs", dialog.Copied(), StringComparison.Ordinal);
    }

    [Fact]
    public void Compose_LeavesOutOnlyWhatIsTooLong_AndStaysWithinTheLimit_AlsoInArabic()
    {
        PromptAddition Card(string title, int letters) => new(title, null, $"## {title}\n\n{new string('م', letters)}") { IsTicked = true };
        PromptAddition[] cards = [Card("Long", 2000), Card("Short", 100), Card("Middle", 300)];

        string added = PromptAdditions.Compose("Fix it", [], cards, 1000);

        Assert.Equal([true, false, false], cards.Select(c => c.IsLeftOut));
        Assert.StartsWith(PromptAdditions.CardsHeading, added, StringComparison.Ordinal);
        Assert.InRange(Encoding.UTF8.GetByteCount(PromptAdditions.Join("Fix it", added)), 800, 1000);
    }

    [Fact]
    public async Task Length_IsShownAtOnce_AndTheTokenEstimateFollows_CountedOffTheCallersThread()
    {
        var tokens = new RecordingTokens();
        using var dialog = new Dialog("Fix the payment", _finder, _root, tokens);
        dialog.ViewModel.PromptText = new string('a', 1500);
        Assert.Equal("Length: 1.5 of 2 KB", dialog.ViewModel.LengthText);

        await UntilAsync(() => dialog.ViewModel.LengthText.Contains("about 1,500 tokens", StringComparison.Ordinal));
        Assert.Contains("estimate", dialog.ViewModel.LengthText);
        Assert.Equal([true], tokens.OnPoolThread.Distinct());
        Assert.Single(tokens.OnPoolThread); // the first text changed before the pause ended
    }

    // ------------------------------------------------------------------ helpers

    private void Write(string relative, string text)
    {
        string path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        for (int i = 0; i < 500 && !done(); i++)
        {
            await Task.Delay(20);
        }

        Assert.True(done());
    }

    private sealed class SlowFileList(string slowRoot) : IRepoFileList
    {
        public ManualResetEventSlim Go { get; } = new();

        public IReadOnlyList<string> List(string root, IReadOnlyList<string> skippedFolders, int max)
        {
            if (root == slowRoot)
            {
                Go.Wait(TimeSpan.FromSeconds(20));
            }

            return new IdrakRepoFileList().List(root, skippedFolders, max);
        }
    }

    private sealed class RecordingTokens : ITokenCounterPort
    {
        public ConcurrentQueue<bool> OnPoolThread { get; } = new();

        public TokenBudgetEstimate EstimateTokens(IReadOnlyList<string> texts)
        {
            OnPoolThread.Enqueue(Thread.CurrentThread.IsThreadPoolThread);
            return new TokenBudgetEstimate(texts.Sum(t => t.Length), 2048, false, null);
        }
    }

    private sealed class Dialog : IDisposable
    {
        private readonly TerminalSessionService _terminals;
        private readonly FakeClipboardPort _clipboard = new();

        public Dialog(string prompt, ProjectFileFinder finder, string folder, ITokenCounterPort? tokens = null)
        {
            _terminals = new TerminalSessionService(
                new ShellProfileCatalog(new ClaudeReviewLauncherTests.PowerShellOnlyEnvironment()), new ClaudeReviewLauncherTests.ScriptedPtyFactory(), _ => null);
            var launcher = new ClaudeCodeReviewLauncher(_terminals, () => null, ClaudeReviewLauncherTests.Fast);
            ViewModel = new SendToClaudeCodeViewModel(
                new CardPrompt(prompt, 1, 0, 0), [folder], launcher, _terminals, _clipboard, Notifications, new InMemorySettingsService(), _ => { }, finder, tokens);
            ViewModel.Start();
        }

        public RecordingNotificationCenter Notifications { get; } = new();

        public SendToClaudeCodeViewModel ViewModel { get; }

        public Task ReadyAsync() => UntilAsync(() => ViewModel.FilesStatus is null);

        public string? Copied()
        {
            ViewModel.CopyCommand.Execute(null);
            return _clipboard.LastSetText;
        }

        public void Dispose()
        {
            ViewModel.Stop();
            _terminals.Dispose();
        }
    }
}
