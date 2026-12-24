using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Search;
using Maswadda.App.AskText;
using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.ClaudeCode;
using Maswadda.Application.Documents;
using Maswadda.Application.Ports;
using Maswadda.Domain.Enums;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.AskText;

/// <summary>C8: ask the files of a folder card; the answer names file and line.</summary>
[Trait("Category", "Ai")]
public sealed class AskFolderTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaFolder_").FullName;

    internal static FolderText Reader => new(new ProjectFileFinder(new IdrakRepoFileList(), new IdrakKeywordSearch()));

    private void Write(string path, string text)
    {
        string full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    [Fact]
    public async Task OnlyTheProjectsOwnTextFiles_AreRead()
    {
        Write("src/Licence.cs", "class Licence { }");
        Write("docs/دليل.md", "الترخيص صالح لمدة سنة");
        Write("bin/Debug/Built.cs", "class Built { }");
        Write("node_modules/x/index.js", "x()");
        Write(".git/config", "[core]");
        Write(".env", "PASSWORD=1");
        Write("notes.txt", "-----BEGIN RSA PRIVATE KEY-----\nabc");
        Write("picture.png", "PNG\0\0\0");
        Write("data.json", new string('1', FolderText.MaxFileBytes + 1));
        Write("empty.txt", " ");

        AiResult<FolderFiles> read = await Reader.ReadAsync(_root);

        Assert.Equal(["docs/دليل.md", "src/Licence.cs"], read.Value!.Files.Select(f => f.Label).Order(StringComparer.Ordinal));
        Assert.Null(read.Value.Notice);
        Assert.Equal(["دليل.md"], (await FindAsync(read.Value.Files, "كم مدة الترخيص؟")).Select(s => Path.GetFileName(s.Label.Split(':')[0])));
    }

    [Fact]
    public async Task EmptyMissingAndCancelledFolders_GiveNoText()
    {
        Assert.Contains("no text files", (await Reader.ReadAsync(_root)).Message);
        Assert.Contains("not found", (await Reader.ReadAsync(Path.Combine(_root, "gone"))).Message);
        Write("a.txt", "a");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Reader.ReadAsync(_root, ct: new CancellationToken(true)));
    }

    [Fact]
    public async Task AskingAFolder_AnswersFromItsFiles_AndASourceNamesTheLine()
    {
        Write("src/A.cs", "class A { }");
        Write("src/Licence.cs", "class Licence\n{\n    bool Check() => true;\n}");
        var answers = new AskTextTests.ScriptedAnswers();
        AskTextViewModel panel = AskTextTests.Panel(new PdfTextTests.ScriptedPdf(AiResult<PdfText>.Fail("not used")), answers);
        await using PadWorkspaceHarness h = await AskTextTests.StartAsync(panel);
        await h.Board.CreateElementAtAsync(CanvasItemType.FolderShortcut, 0, 0, title: "Project", textContent: _root, filePath: _root, originalFileName: "Project", enterEditMode: false);
        FolderShortcutElementViewModel folder = Assert.IsType<FolderShortcutElementViewModel>(Assert.Single(h.Board.Items));
        folder.GetActions(h.Board.CreateActionContext()).Single(a => a.Id == AskTextViewModel.AskFolderAction).Command!.Execute(null);

        await AskTextTests.AskAsync(panel, "Where do we check the licence?");

        Assert.Equal(AiFeatureId.AskFolder, answers.Feature);
        Assert.All(answers.Parts!, p => Assert.Equal(LongTextPlace.Line, p.Place));
        Assert.Equal(["src/A.cs", "src/Licence.cs"], answers.Parts!.Select(p => p.Label).Order(StringComparer.Ordinal));
        Assert.Single(panel.Sources);
        Assert.Single(h.Board.Items);
    }

    private static async Task<IReadOnlyList<LongTextSource>> FindAsync(IReadOnlyList<LongTextPart> parts, string question) =>
        await (await LongTextIndex.BuildAsync(parts, null, default)).FindAsync(question, 8, default);

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
