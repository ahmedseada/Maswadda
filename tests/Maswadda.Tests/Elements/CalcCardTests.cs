using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Variables;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.WritingHelp;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Elements;

/// <summary>The Calc card on a pad: typing, answers level with their lines, copy, undo, variables, and no pause with 1,000 lines.</summary>
[Collection(PauseTests.Name)]
public sealed class CalcCardTests(ITestOutputHelper output) : IAsyncLifetime
{
    private PadWorkspaceHarness _h = null!;
    private Board _pad = null!;

    public async Task InitializeAsync()
    {
        _h = await PadWorkspaceHarness.CreateAsync(dialogs: new ScriptedDialogs(accept: true), withAppServices: true);
        _pad = await _h.CreatePadAsync("Pad");
        await _h.Main.InitializeAsync();
        await _h.Main.ShowPadAsync(_pad.Id);
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    [Fact]
    public void ALineIsTyped_Answered_Saved_AndUndone() => HiddenDesktop.Run(async () =>
    {
        var card = (CalcElementViewModel)(await _h.Board.CreateRegisteredElementAsync(CanvasItemType.Calc, new Point(100, 100), new NewCardTests.NoAnswers()))!;
        Assert.False(card.HasContent);
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        Assert.Equal("price = 1200", Assert.Single(SmallCard.In<TextBlock>(chrome), t => t.Tag is TextBox && t.IsVisible).Text);

        await HiddenDesktop.TypeAsync(window, "a = 6");
        await HiddenDesktop.PressAsync(window, Key.Enter);
        await HiddenDesktop.TypeAsync(window, "a *");
        await card.Calculation;
        Assert.Equal(["6", "not finished"], card.Answers.Select(a => a.Shown));
        await HiddenDesktop.TypeAsync(window, " 7");
        await card.Calculation;
        Assert.Equal(["6", "42"], card.Answers.Select(a => a.Shown));

        await card.CommitEditsAsync();
        Assert.Equal("a = 6\na * 7", (await _h.Items.GetByIdAsync(card.Id))!.TextContent!.ReplaceLineEndings("\n"));
        Assert.True(card.HasContent);
        await ((AsyncRelayCommand)card.ClearContentCommand).ExecuteAsync(null);
        Assert.Empty(card.Answers);
        Assert.True(await _h.Board.UndoAsync());
        await card.Calculation;
        Assert.Equal(["6", "42"], card.Answers.Select(a => a.Shown));
        window.Close();
    });

    [Fact]
    public void AnswersStandLevelWithTheirLines_AlsoWhenScrolled_AndAClickCopiesOne() => HiddenDesktop.Run(async () =>
    {
        CalcElementViewModel card = await AddAsync(string.Join('\n', Enumerable.Range(1, 60).Select(i => i % 3 == 0 ? "only words" : $"{i} * 1000")));
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        CalcAnswers answers = SmallCard.In<CalcAnswers>(chrome).Single();
        TextBox box = SmallCard.In<TextBox>(chrome).Single(b => b.AcceptsReturn);
        Check();
        Assert.Equal(0, answers.Shown[0].Line);

        box.ScrollToEnd();
        await HiddenDesktop.SettleAsync();
        await HiddenDesktop.SettleAsync();
        Check();
        Assert.Equal(58, answers.Shown[^1].Line);

        Assert.True(answers.CopyAt(new Point(5, answers.Shown[^1].Top + 2)));
        Assert.Equal("59000", ((FakeClipboardPort)_h.Services.GetRequiredService<IClipboardPort>()).LastSetText);
        Assert.Equal(58, card.CopiedLine);
        await Task.Delay(CalcElementViewModel.CopiedFor + TimeSpan.FromMilliseconds(300));
        Assert.Equal(-1, card.CopiedLine);
        Assert.False(answers.CopyAt(new Point(5, -50)));
        window.Close();

        void Check()
        {
            Assert.NotEmpty(answers.Shown);
            foreach ((int line, double top, _) in answers.Shown)
            {
                Rect at = box.GetRectFromCharacterIndex(box.GetCharacterIndexFromLineIndex(line));
                Assert.Equal(box.TranslatePoint(at.TopLeft, chrome).Y, answers.TranslatePoint(new Point(0, top), chrome).Y, 1.0);
            }
        }
    });

    [Fact]
    public void AVariableOfThePad_IsUsed_AndFollowed_ButASecretIsNot() => HiddenDesktop.Run(async () =>
    {
        var variables = _h.Services.GetRequiredService<PadVariables>();
        PadVariable rate = await variables.SaveAsync(new PadVariable { BoardId = _pad.Id, Name = "rate" }, "10%");
        await variables.SaveAsync(new PadVariable { BoardId = _pad.Id, Name = "pin", IsSecret = true }, "4321");
        CalcElementViewModel card = await AddAsync("100 + {{rate}}\n{{pin}} * 2");
        await card.Calculation;
        Assert.Equal(["110", "pin has no number"], card.Answers.Select(a => a.Shown));

        await variables.SaveAsync(rate, "20%");
        await HiddenDesktop.SettleAsync();
        await card.Calculation;
        Assert.Equal("120", card.Answers[0].Shown);
        Assert.Contains("{{pin}}", card.ToMarkdown(), StringComparison.Ordinal);
    });

    [Fact]
    public async Task ACopyOnAnotherPad_HasTheSameLines_AndArabicReadsFromTheRight()
    {
        CalcElementViewModel card = await AddAsync("السعر = ١٢٠٠\nالسعر × ١٤٪\nالمجموع");
        Assert.True(card.IsRtl);
        Board other = await _h.CreatePadAsync("Other");
        _h.Board.SelectByIds([card.Id]);
        await ((AsyncRelayCommand)_h.Board.CopySelectedToPadCommand).ExecuteAsync(other.Id);
        Assert.Equal(card.TextContent, Assert.Single(await _h.Items.GetByBoardIdAsync(other.Id)).TextContent);
        card.TextContent += "\n{{x}} { } ; (1);";
        Assert.True(card.IsRtl);
    }

    /// <summary>Measured on its own it is far below; the bound of 100 ms is the owner's.</summary>
    [Fact]
    public void AThousandLines_DoNotStopTheWindow() => HiddenDesktop.Run(async () =>
    {
        CalcElementViewModel card = await AddAsync(string.Join('\n', Enumerable.Range(1, 1000).Select(i => $"line{i} = {i} * 1.5 + 10%")) + "\ntotal");
        await card.Calculation;
        (Window window, ElementChrome chrome) = await SmallCard.ShowAsync(card);
        TextBox box = SmallCard.In<TextBox>(chrome).Single(b => b.AcceptsReturn);
        await Task.Delay(500);
        TimeSpan typing = await UiPause.LongestAsync(async () =>
        {
            box.CaretIndex = box.Text.Length;
            await HiddenDesktop.TypeAsync(window, " + 12345");
            await card.Calculation;
        });
        TimeSpan scrolling = await UiPause.LongestAsync(async () =>
        {
            for (int i = 0; i < 40; i++)
            {
                box.ScrollToVerticalOffset(box.ExtentHeight * i / 40);
                await Task.Delay(10);
            }
        });
        TimeSpan loading = await UiPause.LongestAsync(async () =>
        {
            card.TextContent = "1 + 1\n" + card.TextContent;
            await card.Calculation;
            await Task.Delay(300);
        });
        output.WriteLine($"1,000 lines: typing {typing.TotalMilliseconds:F0} ms, scrolling {scrolling.TotalMilliseconds:F0} ms, new text {loading.TotalMilliseconds:F0} ms");
        Assert.Equal(1002, card.Answers.Count);
        Assert.All(new[] { typing, scrolling, loading }, p => Assert.True(p < UiPause.Allowed, $"{p.TotalMilliseconds} ms"));
        window.Close();
    });

    [Theory]
    [InlineData("Light")]
    [InlineData("Dark")]
    public void Pictures(string theme) => HiddenDesktop.Run(async () =>
    {
        CalcElementViewModel empty = await AddAsync(null);
        CalcElementViewModel filled = await AddAsync("New desk\nprice = 1200\nvat = 14%\nprice + vat\nchairs = 4 * 85.50\n\ntotal\nprice *", "Budget");
        CalcElementViewModel arabic = await AddAsync("السعر = ١٢٠٠\nالضريبة = ١٤٪\nالسعر + الضريبة\n\nالمجموع", "الميزانية");
        await Task.WhenAll(filled.Calculation, arabic.Calculation);
        Border stage = await SmallCard.DrawAsync("calc", theme, empty, filled, arabic);
        Assert.Equal(3, SmallCard.In<CalcAnswers>(stage).Count());
    });

    private async Task<CalcElementViewModel> AddAsync(string? text, string title = "Calc")
    {
        CanvasItem item = CanvasItem.Create(_pad.Id, CanvasItemType.Calc, title, CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, _h.Clock.UtcNow, text);
        await _h.Items.SaveAsync(item);
        _h.Board.LoadSnapshot((await _h.Workspace.LoadBoardAsync(_pad.Id))!);
        return (CalcElementViewModel)_h.Board.Items.Single(i => i.Id == item.Id);
    }
}
