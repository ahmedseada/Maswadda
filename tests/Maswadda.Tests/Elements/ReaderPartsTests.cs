using Maswadda.Application.Elements;
using Xunit;

namespace Maswadda.Tests.Elements;

/// <summary>A long text in short parts loses nothing, and no block is cut where it would change.</summary>
public sealed class ReaderPartsTests
{
    [Fact]
    public void ALongText_ComesInShortParts_InOrder()
    {
        string text = string.Join("\n\n", Enumerable.Range(0, 400).Select(i => $"Paragraph {i} of a long page, with some more words."));

        IReadOnlyList<string> parts = ReaderParts.Of(text);

        Assert.InRange(parts.Count, 8, 40);
        Assert.All(parts, p => Assert.InRange(p.Length, 1, ReaderParts.Characters + 250));
        Assert.Equal(text, string.Join("\n\n", parts));
    }

    [Fact]
    public void ALongTable_RepeatsItsColumns_ButNotItsHeading()
    {
        string text = "| Name | Value |\n|---|---|\n" + string.Join('\n', Enumerable.Range(0, 45).Select(i => $"| n{i} | {i} |"));

        List<string> tables = [.. ReaderParts.Of(text).SelectMany(p => p.Split("\n\n"))];

        Assert.Equal(3, tables.Count);
        Assert.StartsWith("| Name | Value |\n|---|---|\n| n0 | 0 |", tables[0], StringComparison.Ordinal);
        Assert.StartsWith("|  |  |\n|---|---|\n| n20 | 20 |", tables[1], StringComparison.Ordinal);
        Assert.Equal(45, tables.Sum(t => t.Split('\n').Length - 2));
    }

    [Fact]
    public void ALongList_IsCutBetweenItsItems_WithWhatIsUnderThem()
    {
        string text = string.Join('\n', Enumerable.Range(1, 50).Select(i => $"{i}. Item {i}\n   - below {i}"));

        List<string> lists = [.. ReaderParts.Of(text).SelectMany(p => p.Split("\n\n"))];

        Assert.Equal(3, lists.Count);
        Assert.EndsWith("20. Item 20\n   - below 20", lists[0], StringComparison.Ordinal);
        Assert.StartsWith("21. Item 21", lists[1], StringComparison.Ordinal);
        Assert.Equal(text, string.Join('\n', lists));
    }

    [Fact]
    public void Code_KeepsItsEmptyLines_InOnePart()
    {
        string code = "```csharp\n" + string.Join("\n\n", Enumerable.Range(0, 200).Select(i => $"var x{i} = {i};")) + "\n```";

        Assert.Equal([code, "After it."], ReaderParts.Of($"{code}\n\nAfter it."));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("\n\n")]
    public void Nothing_GivesNoParts(string? text) => Assert.Empty(ReaderParts.Of(text));
}
