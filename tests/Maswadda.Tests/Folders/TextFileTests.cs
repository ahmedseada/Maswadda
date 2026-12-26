using System.Text;
using Maswadda.Application.Elements;
using Maswadda.Application.Services;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Xunit;

namespace Maswadda.Tests.Folders;

/// <summary>Reading a text file for a card, and writing it back the way it was.</summary>
public sealed class TextFileTests : IDisposable
{
    private readonly TestFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    public static TheoryData<string, byte[]> Written => new()
    {
        { "UTF-8", new UTF8Encoding(false).GetBytes("مرحبا\nworld\n") },
        { "UTF-8 with mark", [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("مرحبا\r\nworld")] },
        { "UTF-16", [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("مرحبا\r\nworld")] },
        { "UTF-16 big endian", [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes("a\r\nb")] },
        { "Before Unicode", [0x63, 0x61, 0x66, 0xE9, 0x0D, 0x0A, 0x78] },
        { "Old Mac line ends", Encoding.UTF8.GetBytes("a\rb\r") },
        { "Mixed line ends", Encoding.UTF8.GetBytes("a\r\nb\nc") },
        { "Empty", [] }
    };

    [Theory]
    [MemberData(nameof(Written))]
    public void AFile_ComesBackByteForByte(string how, byte[] bytes)
    {
        TextFileRead read = TextFile.Read(_folder.Write("a.txt", bytes), 1000);
        Assert.True(read.Problem == TextFileProblem.None, how);
        Assert.Equal(bytes, TextFile.Encode(read.Text, read.Format!));
        Assert.Equal(TextFile.HashOf(bytes), read.Format!.Hash);
    }

    [Fact]
    public void AnEditorsLineEnds_BecomeThoseOfTheFile()
    {
        TextFileRead read = TextFile.Read(_folder.Write("a.sh", "one\ntwo\n"), 1000);
        Assert.Equal("one\ntwo\nthree"u8.ToArray(), TextFile.Encode("one\ntwo\r\nthree", read.Format!));
    }

    [Fact]
    public void AFileThatIsNoText_TooBig_InUse_OrGone_SaysSo()
    {
        Assert.Equal(TextFileProblem.Binary, TextFile.Read(_folder.Write("a.exe", [0x4D, 0x5A, 0, 1, 2]), 1000).Problem);
        TextFileRead big = TextFile.Read(_folder.Write("big.log", new string('x', 40_000)), 16 * 1024);
        Assert.Equal(TextFileProblem.TooBig, big.Problem);
        Assert.Equal("big.log is too big for a card (39 KB; the limit in Settings is 16 KB).", big.Message);
        Assert.Equal("gone.txt is no longer there.", TextFile.Read(_folder.At("gone.txt"), 1000).Message);
        string busy = _folder.Write("busy.txt", "x");
        using (new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal(TextFileProblem.Unreadable, TextFile.Read(busy, 1000).Problem);
        }
    }

    [Theory]
    [InlineData("setup.exe", true)]
    [InlineData("SETUP.EXE. ", true)]
    [InlineData("run.bat", true)]
    [InlineData("run.cmd", true)]
    [InlineData("go.ps1", true)]
    [InlineData("a.vbs", true)]
    [InlineData("App.lnk", true)]
    [InlineData("setup.msi", true)]
    [InlineData("report.pdf.scr", true)]
    [InlineData("notes.txt", false)]
    [InlineData("Program.cs", false)]
    [InlineData("exe", false)]
    public void Programs_AreKnown(string name, bool runs) => Assert.Equal(runs, FileTypeClassifier.RunsWhenOpened(name));

    [Fact]
    public void TheFileOfACard_IsOnlyThatCards()
    {
        TextFileRead read = TextFile.Read(_folder.Write("a.txt", "one\r\ntwo"), 1000);
        CanvasItem card = CanvasItem.Create(Guid.NewGuid(), CanvasItemType.Code, "a.txt", CanvasRect.Create(0, 0, 100, 100), StorageMode.Inline, DateTimeOffset.UtcNow, textContent: read.Text);
        CodeFileLink link = CodeFileLink.For(card.Id, _folder.At("a.txt"), read.Text, read.Format!);
        card.SetMetadata(link.In(CardMetadata.Parse(null)).ToJson(), DateTimeOffset.UtcNow);
        Assert.Equal(link, CodeFileLink.Of(card));
        Assert.True(link.IsSameText("one\ntwo"));
        Assert.False(link.IsSameText("one\ntwo "));

        CanvasItem copy = CanvasItem.Create(card.BoardId, CanvasItemType.Code, "a.txt", card.Bounds, StorageMode.Inline, DateTimeOffset.UtcNow, textContent: read.Text);
        copy.SetMetadata(card.Metadata, DateTimeOffset.UtcNow);
        Assert.Null(CodeFileLink.Of(copy));
    }
}
