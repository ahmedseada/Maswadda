using Maswadda.App.Terminal;
using Xunit;

namespace Maswadda.Tests.Terminal;

[Trait("Category", "Terminal")]
public sealed class TerminalScreenBufferTests
{
    private const string Esc = "\u001b";

    [Fact]
    public void Feed_PlainTextWithCrLf_WritesLines()
    {
        var buffer = new TerminalScreenBuffer(20, 5);

        buffer.Feed("hello\r\nworld");

        Assert.Equal("hello\nworld", buffer.GetScreenText());
        Assert.Equal(1, buffer.CursorY);
        Assert.Equal(5, buffer.CursorX);
    }

    [Fact]
    public void Feed_ExactlyFullLineThenCrLf_DoesNotInsertBlankLine()
    {
        var buffer = new TerminalScreenBuffer(5, 4);

        buffer.Feed("abcde\r\nfg");

        Assert.Equal("abcde\nfg", buffer.GetScreenText());
    }

    [Fact]
    public void Feed_PastLastColumn_WrapsToNextLine()
    {
        var buffer = new TerminalScreenBuffer(5, 4);

        buffer.Feed("abcdefg");

        Assert.Equal("abcde\nfg", buffer.GetScreenText());
        Assert.Equal((2, 1), (buffer.CursorX, buffer.CursorY));
    }

    [Fact]
    public void Feed_SgrColors_StoresIndexedRgbAndAttributes()
    {
        var buffer = new TerminalScreenBuffer(20, 3);

        buffer.Feed($"{Esc}[1;31mA{Esc}[0m{Esc}[38;2;10;20;30mB{Esc}[48;5;200mC{Esc}[7mD{Esc}[m");

        lock (buffer.SyncRoot)
        {
            TerminalCell a = buffer.GetCellUnsafe(0, 0);
            Assert.True(TerminalColor.IsIndexed(a.Foreground, out int red));
            Assert.Equal(1, red);
            Assert.True(a.Attributes.HasFlag(CellAttributes.Bold));

            TerminalCell b = buffer.GetCellUnsafe(0, 1);
            Assert.True(TerminalColor.IsRgb(b.Foreground, out uint rgb));
            Assert.Equal(0x0A141Eu, rgb);
            Assert.Equal(CellAttributes.None, b.Attributes);

            TerminalCell c = buffer.GetCellUnsafe(0, 2);
            Assert.True(TerminalColor.IsIndexed(c.Background, out int bg));
            Assert.Equal(200, bg);

            TerminalCell d = buffer.GetCellUnsafe(0, 3);
            Assert.True(d.Attributes.HasFlag(CellAttributes.Inverse));
        }
    }

    [Fact]
    public void Feed_CursorPositionAndEraseLine()
    {
        var buffer = new TerminalScreenBuffer(10, 3);

        buffer.Feed("0123456789");
        buffer.Feed($"{Esc}[1;4H{Esc}[K");
        buffer.Feed($"{Esc}[3;2HX");

        Assert.Equal("012\n\n X", buffer.GetScreenText());
    }

    [Fact]
    public void Feed_EraseDisplayAll_ClearsScreenButKeepsCursor()
    {
        var buffer = new TerminalScreenBuffer(10, 3);
        buffer.Feed("abc\r\ndef");

        buffer.Feed($"{Esc}[2J");

        Assert.Equal(string.Empty, buffer.GetScreenText());
        Assert.Equal((3, 1), (buffer.CursorX, buffer.CursorY));
    }

    [Fact]
    public void Feed_MoreLinesThanRows_ScrollsIntoScrollback()
    {
        var buffer = new TerminalScreenBuffer(10, 3);

        buffer.Feed("l1\r\nl2\r\nl3\r\nl4\r\nl5");

        Assert.Equal(2, buffer.ScrollbackCount);
        Assert.Equal("l1", buffer.GetLineText(0));
        Assert.Equal("l2", buffer.GetLineText(1));
        Assert.Equal("l3\nl4\nl5", buffer.GetScreenText());
    }

    [Fact]
    public void Feed_ClearScrollbackSequence_DropsHistory()
    {
        var buffer = new TerminalScreenBuffer(10, 2);
        buffer.Feed("a\r\nb\r\nc\r\nd");
        Assert.Equal(2, buffer.ScrollbackCount);

        buffer.Feed($"{Esc}[3J");

        Assert.Equal(0, buffer.ScrollbackCount);
        Assert.Equal(2, buffer.LinesDropped);
    }

    [Fact]
    public void Scrollback_IsCappedAndCountsDroppedLines()
    {
        var buffer = new TerminalScreenBuffer(10, 2, maxScrollback: 10);

        for (int i = 0; i < 50; i++)
        {
            buffer.Feed($"line{i}\r\n");
        }

        Assert.InRange(buffer.ScrollbackCount, 10, 11);
        Assert.Equal(49 - buffer.ScrollbackCount, (int)buffer.LinesDropped);
        Assert.Equal($"line{buffer.LinesDropped}", buffer.GetLineText(0));
    }

    [Fact]
    public void Feed_SequenceSplitAcrossChunks_IsParsed()
    {
        var buffer = new TerminalScreenBuffer(10, 2);

        buffer.Feed($"{Esc}[");
        buffer.Feed("3");
        buffer.Feed("2mR");

        lock (buffer.SyncRoot)
        {
            TerminalCell cell = buffer.GetCellUnsafe(0, 0);
            Assert.Equal('R', cell.Rune);
            Assert.True(TerminalColor.IsIndexed(cell.Foreground, out int green));
            Assert.Equal(2, green);
        }
    }

    [Fact]
    public void Feed_CharsetDesignation_IsNotPrinted()
    {
        var buffer = new TerminalScreenBuffer(10, 2);

        buffer.Feed($"{Esc}(Bok{Esc})0");

        Assert.Equal("ok", buffer.GetScreenText());
    }

    [Fact]
    public void Feed_DecLineDrawing_MapsToBoxCharacters()
    {
        var buffer = new TerminalScreenBuffer(10, 2);

        buffer.Feed($"{Esc}(0lqk{Esc}(B");

        Assert.Equal("┌─┐", buffer.GetScreenText());
    }

    [Fact]
    public void Feed_OscWindowTitle_RaisesTitleChanged()
    {
        var buffer = new TerminalScreenBuffer(10, 2);
        string? title = null;
        buffer.TitleChanged += t => title = t;

        buffer.Feed($"{Esc}]0;My Shell\u0007prompt");

        Assert.Equal("My Shell", title);
        Assert.Equal("prompt", buffer.GetScreenText());
    }

    [Theory]
    [InlineData("\u001b]9;9;\"C:\\Work\\Repo\"\u001b\\", "\"C:\\Work\\Repo\"")]
    [InlineData("\u001b]9;9;/c/Users/me\u001b\\", "/c/Users/me")]
    [InlineData("\u001b]7;file://host/C:/Temp\u0007", "file://host/C:/Temp")]
    [InlineData("\u001b]633;P;Cwd=D:\\x\u0007", "D:\\x")]
    public void Feed_WorkingDirectoryReports_RaiseRawPath(string sequence, string expected)
    {
        var buffer = new TerminalScreenBuffer(20, 2);
        string? reported = null;
        buffer.WorkingDirectoryReported += d => reported = d;

        buffer.Feed(sequence + "PS>");

        Assert.Equal(expected, reported);
        Assert.Equal("PS>", buffer.GetScreenText());
    }

    [Fact]
    public void Feed_CursorPositionReport_RequestsResponse()
    {
        var buffer = new TerminalScreenBuffer(20, 5);
        string? response = null;
        buffer.ResponseRequested += r => response = r;

        buffer.Feed($"ab\r\ncd{Esc}[6n");

        Assert.Equal($"{Esc}[2;3R", response);
    }

    [Fact]
    public void Feed_AlternateScreen_RestoresMainScreenOnExit()
    {
        var buffer = new TerminalScreenBuffer(10, 3);
        buffer.Feed("main");

        buffer.Feed($"{Esc}[?1049h{Esc}[Hvim");
        Assert.True(buffer.IsAlternateScreen);
        Assert.Equal("vim", buffer.GetScreenText());

        buffer.Feed($"{Esc}[?1049l");
        Assert.False(buffer.IsAlternateScreen);
        Assert.Equal("main", buffer.GetScreenText());
        Assert.Equal((4, 0), (buffer.CursorX, buffer.CursorY));
    }

    [Fact]
    public void Feed_ScrollRegionAndReverseIndex_ShiftOnlyInsideRegion()
    {
        var buffer = new TerminalScreenBuffer(5, 4);
        buffer.Feed("a\r\nb\r\nc\r\nd");

        // Region rows 2-3; cursor to row 2; reverse index scrolls the region down.
        buffer.Feed($"{Esc}[2;3r{Esc}[2;1H{Esc}M");

        Assert.Equal("a\n\nb\nd", buffer.GetScreenText());
    }

    [Fact]
    public void Feed_InsertAndDeleteCharacters()
    {
        var buffer = new TerminalScreenBuffer(10, 2);
        buffer.Feed("abcdef");

        buffer.Feed($"{Esc}[1;2H{Esc}[2P");
        Assert.Equal("adef", buffer.GetScreenText());

        buffer.Feed($"{Esc}[1;2H{Esc}[1@X");
        Assert.Equal("aXdef", buffer.GetScreenText());
    }

    [Fact]
    public void Feed_WideCharacter_OccupiesTwoCells()
    {
        var buffer = new TerminalScreenBuffer(10, 2);

        buffer.Feed("中a");

        lock (buffer.SyncRoot)
        {
            Assert.Equal('中', buffer.GetCellUnsafe(0, 0).Rune);
            Assert.True(buffer.GetCellUnsafe(0, 1).IsContinuation);
            Assert.Equal('a', buffer.GetCellUnsafe(0, 2).Rune);
        }

        Assert.Equal(3, buffer.CursorX);
        Assert.Equal("中a", buffer.GetScreenText());
    }

    [Fact]
    public void Feed_SurrogatePairSplitAcrossChunks_IsOneCharacter()
    {
        var buffer = new TerminalScreenBuffer(10, 2);
        string emoji = char.ConvertFromUtf32(0x1F600);

        buffer.Feed(emoji[..1]);
        buffer.Feed(emoji[1..] + "!");

        Assert.Equal(emoji + "!", buffer.GetScreenText());
        Assert.Equal(3, buffer.CursorX);
    }

    [Fact]
    public void Feed_ArabicText_IsStoredInOrder()
    {
        var buffer = new TerminalScreenBuffer(20, 2);

        buffer.Feed("مسودة");

        Assert.Equal("مسودة", buffer.GetScreenText());
    }

    [Fact]
    public void Resize_ShrinkingRows_KeepsCursorRowAndPushesTopToScrollback()
    {
        var buffer = new TerminalScreenBuffer(10, 5);
        buffer.Feed("r1\r\nr2\r\nr3\r\nr4\r\nr5");

        buffer.Resize(10, 3);

        Assert.Equal("r3\nr4\nr5", buffer.GetScreenText());
        Assert.Equal(2, buffer.ScrollbackCount);
        Assert.Equal(2, buffer.CursorY);
    }

    [Fact]
    public void Resize_ShrinkingRowsWithBlankBottom_DropsBlankRowsFirst()
    {
        var buffer = new TerminalScreenBuffer(10, 5);
        buffer.Feed("prompt>");

        buffer.Resize(8, 2);

        Assert.Equal("prompt>", buffer.GetScreenText());
        Assert.Equal(0, buffer.ScrollbackCount);
        Assert.Equal((7, 0), (buffer.CursorX, buffer.CursorY));
    }

    [Fact]
    public void GetText_AcrossLines_JoinsWithCrLfAndTrims()
    {
        var buffer = new TerminalScreenBuffer(10, 3);
        buffer.Feed("first   \r\nsecond\r\nthird");

        string text = buffer.GetText(0, 2, 2, 2);

        Assert.Equal("rst\r\nsecond\r\nthi", text);
    }

    [Fact]
    public void GetWordBounds_FindsWordUnderColumn()
    {
        var buffer = new TerminalScreenBuffer(30, 2);
        buffer.Feed("cd C:\\Work\\Repo && ls");

        (int start, int end) = buffer.GetWordBounds(0, 6);

        Assert.Equal((3, 14), (start, end));
    }

    [Fact]
    public void Feed_BracketedPasteAndApplicationCursorModes_AreTracked()
    {
        var buffer = new TerminalScreenBuffer(10, 2);

        buffer.Feed($"{Esc}[?2004h{Esc}[?1h{Esc}[?25l");

        Assert.True(buffer.BracketedPasteMode);
        Assert.True(buffer.ApplicationCursorKeys);
        Assert.False(buffer.CursorVisible);

        buffer.Feed($"{Esc}[?2004l{Esc}[?1l{Esc}[?25h");

        Assert.False(buffer.BracketedPasteMode);
        Assert.False(buffer.ApplicationCursorKeys);
        Assert.True(buffer.CursorVisible);
    }

    [Theory]
    [InlineData(0x61, 1)]
    [InlineData(0x0645, 1)]
    [InlineData(0x0301, 0)]
    [InlineData(0x4E2D, 2)]
    [InlineData(0x1F600, 2)]
    public void RuneWidth_ClassifiesCharacters(int rune, int expected) =>
        Assert.Equal(expected, TerminalScreenBuffer.RuneWidth(rune));

    [Fact]
    public void Modes_FollowTheProgram_AndEndWithIt()
    {
        var buffer = new TerminalScreenBuffer(20, 5);
        buffer.Feed("before" + Esc + "[?1049h" + Esc + "[?1002;1006;1004;2004;2026;9001;1h" + Esc + "[?1007l" + Esc + "[>1u" + Esc + "[>4;2m" + Esc + "[2;3r" + Esc + "]0;half a title");

        Assert.Equal((TerminalMouseTracking.Drag, TerminalMouseEncoding.Sgr), (buffer.MouseTracking, buffer.MouseEncoding));
        Assert.True(buffer.FocusReporting && buffer.IsUpdating && !buffer.AlternateScroll);
        Assert.Equal(TerminalKeyModes.ApplicationCursor | TerminalKeyModes.ConsoleRecords | TerminalKeyModes.ModifyOtherKeys | TerminalKeyModes.Disambiguate, buffer.KeyModes);

        buffer.EndProgram();
        buffer.Feed("\r\nended");

        Assert.Equal((TerminalMouseTracking.None, TerminalMouseEncoding.Default), (buffer.MouseTracking, buffer.MouseEncoding));
        Assert.True(!buffer.FocusReporting && !buffer.IsUpdating && buffer.AlternateScroll && !buffer.BracketedPasteMode && !buffer.IsAlternateScreen);
        Assert.Equal(TerminalKeyModes.None, buffer.KeyModes);
        Assert.Equal("before\nended", buffer.GetScreenText());
    }

    [Fact]
    public void ShellPrompt_AfterACrash_KeepsBothScreensText()
    {
        var buffer = new TerminalScreenBuffer(20, 3);
        buffer.Feed("before" + Esc + "[?1049h" + Esc + "[?1003;1004;9001h" + Esc + "[Hpicture\r\n");

        buffer.Feed(Esc + "]9;9;C:\\" + Esc + "\\C:\\>");

        Assert.Equal(TerminalMouseTracking.None, buffer.MouseTracking);
        Assert.True(buffer.FocusReporting);
        Assert.False(buffer.IsAlternateScreen);
        Assert.Equal("before", buffer.GetLineText(0));
        Assert.Equal("picture\nC:\\>", buffer.GetScreenText());
    }

    [Fact]
    public void KeyboardFlags_AreAskedPushedAndPopped_ForEachScreen()
    {
        var buffer = new TerminalScreenBuffer(20, 3);
        var answers = new List<string>();
        buffer.ResponseRequested += answers.Add;

        buffer.Feed(Esc + "[?u" + Esc + "[>5u" + Esc + "[?u");
        buffer.Feed(Esc + "[?1049h" + Esc + "[?u" + Esc + "[=1;1u" + Esc + "[?u" + Esc + "[<u" + Esc + "[?1049l" + Esc + "[?u" + Esc + "[<9u" + Esc + "[?u" + Esc + "[?4m");

        Assert.Equal(["\u001b[?0u\u001b[?1u", "\u001b[?0u\u001b[?1u\u001b[?1u\u001b[?0u\u001b[>4;0m"], answers);
    }

    [Theory]
    [InlineData("e\u0301x", 2)] // a letter and its mark
    [InlineData("\u0628\u0650\u0633\u0652\u0645", 3)] // vowel marks
    [InlineData("\u2764\uFE0Fx", 3)] // shown as emoji
    [InlineData("1\uFE0F\u20E3x", 3)]
    [InlineData("\U0001F468\u200D\U0001F469\u200D\U0001F467x", 3)] // a family
    [InlineData("\U0001F44D\U0001F3FDx", 3)] // a skin tone
    [InlineData("\U0001F3F3\uFE0F\u200D\U0001F308x", 3)]
    [InlineData("\U0001F600\u4E2D", 4)]
    public void CharactersMadeOfSeveral_TakeTheCellsOfOne_AndKeepTheirText(string text, int cells)
    {
        var buffer = new TerminalScreenBuffer(20, 3);

        buffer.Feed(text);

        Assert.Equal(cells, buffer.CursorX);
        Assert.Equal(text, buffer.GetScreenText());
    }

    [Fact]
    public void EmojiAtTheRightEdge_WrapsTheNextCharacter()
    {
        var buffer = new TerminalScreenBuffer(4, 3);

        buffer.Feed("ab\u2764\uFE0Fc");

        Assert.Equal("ab\u2764\uFE0F\nc", buffer.GetScreenText());
    }

    [Fact]
    public void Repeat_PrintsTheLastCharacterAgain()
    {
        var buffer = new TerminalScreenBuffer(20, 3);

        buffer.Feed("a-" + Esc + "[4bb");

        Assert.Equal("a-----b", buffer.GetScreenText());
    }

    [Fact]
    public void Underline_WithAKind_ChangesNothingElse()
    {
        var buffer = new TerminalScreenBuffer(20, 3);

        buffer.Feed(Esc + "[1;4:3;38:2::1:2:3ma" + Esc + "[4:0mb");

        TerminalCell a = buffer.GetCellUnsafe(0, 0);
        Assert.Equal((CellAttributes.Bold | CellAttributes.Underline, TerminalColor.Rgb(1, 2, 3)), (a.Attributes, a.Foreground));
        Assert.Equal((CellAttributes.Bold, TerminalColor.Rgb(1, 2, 3)), (buffer.GetCellUnsafe(0, 1).Attributes, buffer.GetCellUnsafe(0, 1).Foreground));
    }

    [Fact]
    public void AlternateScreen_KeepsItsOwnSavedCursorAndScrollRegion()
    {
        var buffer = new TerminalScreenBuffer(10, 4);

        buffer.Feed("a\r\nb" + Esc + "[?1049h" + Esc + "[4;4H" + Esc + "7" + Esc + "[2;3r" + Esc + "[?1049l");
        Assert.Equal((1, 1), (buffer.CursorX, buffer.CursorY));

        buffer.Feed("\r\nc\r\nd\r\ne");
        Assert.Equal("b\nc\nd\ne", buffer.GetScreenText());
    }

    [Fact]
    public void ResizeInTheAlternateScreen_KeepsTheLineTheShellComesBackTo()
    {
        var buffer = new TerminalScreenBuffer(10, 5);
        buffer.Feed("1\r\n2\r\n3\r\n4\r\n5>" + Esc + "[?1049hfull");

        buffer.Resize(8, 3);
        buffer.Feed(Esc + "[?1049lx");

        Assert.Equal("3\n4\n5>x", buffer.GetScreenText());
        Assert.Equal("2", buffer.GetLineText(1));
    }

    [Fact]
    public void EraseHalfOfAWideCharacter_ErasesTheOtherHalf()
    {
        var buffer = new TerminalScreenBuffer(10, 3);

        buffer.Feed("a\u4E2Db" + Esc + "[1;3H" + Esc + "[K");

        Assert.Equal("a", buffer.GetScreenText());
    }
}
