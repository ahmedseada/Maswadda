using System.Text;
using Maswadda.Application.AppExport;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Voice;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Xunit;

namespace Maswadda.Tests.TextRows;

/// <summary>The logic of the Assumptions and Steps cards, without a window.</summary>
public sealed class TextRowsCoreTests
{
    [Fact]
    public void NewCards_HaveOneRowToTypeIn_ThatIsNotSaved()
    {
        var assumptions = AssumptionsElementCore.Load(null);
        Assert.True(Assert.Single(assumptions.Rows).IsBlank);
        Assert.Equal("""{"items":[]}""", assumptions.Save());
        Assert.Equal((string.Empty, string.Empty), (assumptions.Summary, assumptions.ToPlainText()));

        var steps = StepsElementCore.Load("  ");
        Assert.True(Assert.Single(steps.Rows).IsBlank);
        Assert.Equal("""{"steps":[],"mode":"Process","current":0}""", steps.Save());
        Assert.False(steps.IsFinished || steps.CanGoNext || steps.CanGoBack);
    }

    [Fact]
    public void Split_KeepsStateAndNoteWithTheText()
    {
        AssumptionsElementCore core = Assumptions("""{"items":[{"text":"one two","note":"n","state":"Wrong"}]}""");
        Assumption first = core.Rows[0];
        Assert.Equal("two", core.Split(first, 3).Text);
        Assert.Equal(("one", "n", AssumptionState.Wrong), (first.Text, first.Note, first.State));
        Assert.Same(first, core.Split(first, 0)); // an empty row comes above
        Assert.Equal(["", "one", "two"], core.Rows.Select(r => r.Text));
        Assert.Same(core.Rows[0], core.Split(core.Rows[0], 0)); // an empty row makes no second one
        Assert.Equal("1 open · 1 wrong", core.Summary);
        Assert.Equal(2, AssumptionsElementCore.Load(core.Save()).Rows.Count);
    }

    [Fact]
    public void RemoveMoveAndAdd()
    {
        StepsElementCore core = Steps("a", "b", "c");
        Assert.Same(core.Rows[0], core.Remove(core.Rows[1]));
        Assert.True(core.Move(core.Rows[1], 0));
        Assert.False(core.Move(core.Rows[0], -4));
        Assert.Equal(["c", "a"], core.Rows.Select(r => r.Text));
        Assert.Same(core.AddLast(), core.AddLast());
        Assert.Equal(3, core.Rows.Count);
        foreach (Step step in core.Rows.ToList())
        {
            core.Remove(step);
        }

        Assert.True(Assert.Single(core.Rows).IsBlank);
        Assert.Same(core.Rows[0], core.Current);
    }

    [Fact]
    public void ManyPastedLines_BecomeRows_InTheMiddleOfAText()
    {
        AssumptionsElementCore core = Assumptions("""{"items":[{"text":"startend"},{"text":"last"}]}""");
        Assert.Null(core.Paste(core.Rows[0], 0, 0, "only one line\r\n"));
        (Assumption row, int caret) = core.Paste(core.Rows[0], 5, 0, "- one\r\n\r\n2. [x] two\n   if wrong: ask\n* [wrong] ثلاثة")!.Value;
        Assert.Equal(["startone", "two", "ثلاثةend", "last"], core.Rows.Select(r => r.Text));
        Assert.Equal((AssumptionState.True, "ask", AssumptionState.Wrong), (core.Rows[1].State, core.Rows[1].Note, core.Rows[2].State));
        Assert.Equal((core.Rows[2], 5), (row, caret));

        core = new AssumptionsElementCore();
        core.Paste(core.Rows[0], 0, 0, string.Join("\r\n", Enumerable.Range(1, 500).Select(i => $"line {i}")));
        Assert.Equal(500, core.Rows.Count);
        Assert.Equal("500 open", core.Summary);
    }

    [Theory]
    [InlineData("""{"items":[null,{"text":"a","state":"nonsense"},"b",{"text":null},7,{"TEXT":"c","state":true},[1],{"text":"d","state":2,"note":{}}],"more":{"x":1}}""", "a:Open b:Open 7:Open c:True d:Wrong")]
    [InlineData("""{"items":{"text":"a"}}""", "")]
    [InlineData("""{"items":null}""", "")]
    [InlineData("""{"other":1}""", "")]
    [InlineData("- [x] a\n- [ ] b\n[!] c", "a:True b:Open c:Wrong")]
    public void DamagedAndOlderAssumptions_AreReadAsFarAsTheyGo(string stored, string expected)
    {
        AssumptionsElementCore core = Assumptions(stored);
        Assert.Equal(expected, string.Join(' ', core.Filled.Select(r => $"{r.Text}:{r.State}")));
        Assert.Equal(core.Save(), Assumptions(core.Save()).Save());
    }

    [Theory]
    [InlineData("""{"steps":[{"text":"a"},{"text":"b"}],"mode":"Zigzag","current":99}""", StepsMode.Process, 2)]
    [InlineData("""{"steps":[{"text":"a"},{"text":"b"}],"mode":7,"current":-3}""", StepsMode.Process, 0)]
    [InlineData("""{"steps":["a",{"text":"b"}],"mode":"stepper","current":"1"}""", StepsMode.Stepper, 1)]
    [InlineData("1. a\n2) b", StepsMode.Process, 0)]
    [InlineData("1. [done] a\n2. [now] b", StepsMode.Stepper, 1)]
    [InlineData("- [x] a\n- [x] b", StepsMode.Stepper, 2)]
    public void DamagedAndOlderSteps_AreReadAsFarAsTheyGo(string stored, StepsMode mode, int current)
    {
        StepsElementCore core = StepsElementCore.Load(stored);
        Assert.Equal(["a", "b"], core.Rows.Select(r => r.Text));
        Assert.Equal((mode, current == 2), (core.Mode, core.IsFinished));
        core.Save();
        Assert.Equal(current, core.Data.Current);
    }

    [Fact]
    public void ACutOffText_IsNotLost()
    {
        const string Cut = """{"items":[{"text":"important"},{"te""";
        Assert.Contains("important", Assumptions(Cut).ToPlainText(), StringComparison.Ordinal);
        Assert.Contains("important", StepsElementCore.Load(Cut).ToPlainText(), StringComparison.Ordinal);
    }

    [Fact]
    public void Stepper_GoesForwardBackAndToAStep_Finishes_AndStartsAgain()
    {
        StepsElementCore core = Steps("a", "b", "c");
        core.AddLast(); // an empty one is passed over
        core.GoNext();
        Assert.Equal(("b", true, false), (core.Current!.Text, core.IsDone(core.Rows[0]), core.IsDone(core.Rows[1])));
        core.GoNext();
        core.GoNext();
        Assert.True(core.IsFinished && core.CanGoBack && !core.CanGoNext);
        Assert.True(StepsElementCore.Load(core.Save()).IsFinished);
        core.GoBack();
        Assert.Equal("c", core.Current!.Text);
        core.GoTo(core.Rows[0]);
        Assert.False(core.CanGoBack);
        core.GoTo(core.Rows[2]);
        core.GoNext();
        core.Restart();
        Assert.Equal("a", core.Current!.Text);
    }

    [Fact]
    public void ThePlaceIsAStep_NotANumber()
    {
        StepsElementCore core = Steps("a", "b", "c");
        Step b = core.Rows[1];
        core.GoTo(b);
        core.Move(b, 2);
        Assert.Same(b, core.Current);
        core.Split(core.Rows[0], 0); // an empty row above everything
        Assert.Same(b, core.Current);
        core.Save();
        Assert.Equal(2, core.Data.Current);
        core.Remove(b);
        Assert.Equal("c", core.Current!.Text);
        core.GoNext();
        Assert.True(core.IsFinished);
        Assert.Same(core.AddLast(), core.Current); // a step after a finished list is the one to do now
        Assert.Equal(2, StepsElementCore.Load(core.Save()).Rows.Count);
    }

    [Fact]
    public void SwitchingTheMode_KeepsEverything()
    {
        StepsElementCore core = StepsElementCore.Load("""{"steps":[{"text":"a","note":"n"},{"text":"ب"}],"mode":"Stepper","current":1}""");
        string before = core.Save();
        core.Mode = StepsMode.Process;
        StepsElementCore again = StepsElementCore.Load(core.Save());
        Assert.Equal("1. a\n   n\n2. ب", again.ToPlainText());
        again.Mode = StepsMode.Stepper;
        Assert.Equal(before, again.Save());
    }

    [Fact]
    public void TextForms_CanBeReadBack()
    {
        AssumptionsElementCore a = Assumptions("""{"items":[{"text":"one","state":"True"},{"text":"اثنان","note":"نسأل","state":"Wrong"}]}""");
        Assert.Equal("[true] one\n[wrong] اثنان\n   if wrong: نسأل", a.ToPlainText());
        Assert.Equal(a.Save(), Assumptions(a.ToPlainText()).Save());
        Assert.Equal("## T\n\n- **True:** one\n- **Wrong:** اثنان\n  - If wrong: نسأل", a.ToMarkdown("T"));

        StepsElementCore s = StepsElementCore.Load("""{"steps":[{"text":"one"},{"text":"two","note":"n"}],"mode":"Stepper","current":1}""");
        Assert.Equal("1. [done] one\n2. [now] two\n   n", s.ToPlainText());
        Assert.Equal(s.Save(), StepsElementCore.Load(s.ToPlainText()).Save());
        Assert.Equal("1. [x] one\n2. [ ] **two**\n   n", s.ToMarkdown(string.Empty));
    }

    [Fact]
    public void OtherPartsOfTheApp_ReadWords_AndNoData()
    {
        CanvasItem a = Card(CanvasItemType.Assumptions, """{"items":[{"text":"السوق ثابت","note":"نغير الخطة","state":"Wrong"}]}""");
        CanvasItem s = Card(CanvasItemType.Steps, """{"steps":[{"text":"Pick"},{"text":"Pack"}],"mode":"Stepper","current":1}""");
        Assert.Equal("Card\n[wrong] السوق ثابت\n   if wrong: نغير الخطة", DefaultCardPlainTextProvider.Instance.GetPlainText(a));
        Assert.Equal("1. [done] Pick\n2. [now] Pack", CardView.From(s).Text);
        Assert.Contains("- **Wrong:** السوق ثابت", BoardMarkdownExporter.CardMarkdown(a, 2), StringComparison.Ordinal);
        Assert.Contains("2. [ ] **Pack**", BoardMarkdownExporter.CardMarkdown(s, 2), StringComparison.Ordinal);

        CardSpeech arabic = CardSpeechText.Build(new CardContent(a.Id, a.BoardId, a.ItemType, "Assumptions", a.TextContent, a.Bounds))!;
        Assert.Equal("ar", arabic.Language);
        Assert.Contains("خاطئة", arabic.Text, StringComparison.Ordinal);
        Assert.Contains("نغير الخطة", arabic.Text, StringComparison.Ordinal);
        Assert.Contains("Now: Pack", CardSpeechText.Build(new CardContent(s.Id, s.BoardId, s.ItemType, "Steps", s.TextContent, s.Bounds))!.Text, StringComparison.Ordinal);

        Assert.True(ExportRules.Goes(CanvasItemType.Assumptions) && ExportRules.Goes(CanvasItemType.Steps));
        Assert.False(PrivateCards.Has(CanvasItemType.Assumptions) || PrivateCards.Has(CanvasItemType.Steps));
    }

    private static AssumptionsElementCore Assumptions(string stored) => AssumptionsElementCore.Load(stored);

    private static StepsElementCore Steps(params string[] texts) => StepsElementCore.Load(new StringBuilder().AppendJoin('\n', texts).ToString());

    private static CanvasItem Card(CanvasItemType type, string text) =>
        CanvasItem.Create(Guid.NewGuid(), type, "Card", CanvasRect.Create(0, 0, 300, 200), StorageMode.Inline, DateTimeOffset.UnixEpoch, text);
}
