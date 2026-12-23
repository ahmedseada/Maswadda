using Maswadda.Application.StagedWriting;
using Maswadda.Application.StagedWriting.Diff;
using Xunit;

namespace Maswadda.Tests.StagedWriting;

[Trait("Category", "StagedWriting")]
public sealed class DiffMergeAndParsingTests
{
    // ------------------------------------------------------------------ unified diff

    [Fact]
    public void UnifiedDiff_ModifiedFile_HasGitHeadersAndHunks()
    {
        string before = string.Join("\n", Enumerable.Range(1, 10).Select(i => $"line{i}")) + "\n";
        string after = before.Replace("line2\n", "line2 changed\n", StringComparison.Ordinal) + "line11\n";

        string diff = UnifiedDiffWriter.Write("src/App.cs", before, after);

        Assert.StartsWith("diff --git a/src/App.cs b/src/App.cs\n--- a/src/App.cs\n+++ b/src/App.cs\n", diff);
        Assert.Contains("@@ -1,5 +1,5 @@\n line1\n-line2\n+line2 changed\n line3\n", diff);
        Assert.Contains("@@ -8,3 +8,4 @@\n line8\n line9\n line10\n+line11\n", diff);
        Assert.Equal((2, 1), UnifiedDiffWriter.CountChanges(diff));
    }

    [Fact]
    public void UnifiedDiff_NewAndDeletedFiles_UseDevNull()
    {
        string added = UnifiedDiffWriter.Write("docs/new.md", null, "a\nb\n");
        string deleted = UnifiedDiffWriter.Write("old.txt", "x\n", null);

        Assert.Contains("new file mode 100644\n--- /dev/null\n+++ b/docs/new.md\n@@ -0,0 +1,2 @@\n+a\n+b\n", added);
        Assert.Contains("deleted file mode 100644\n--- a/old.txt\n+++ /dev/null\n@@ -1 +0,0 @@\n-x\n", deleted);
    }

    [Fact]
    public void UnifiedDiff_OnlyFinalNewlineDiffers_IsStillAChange()
    {
        string diff = UnifiedDiffWriter.Write("a.txt", "a\nb", "a\nb\n");

        Assert.Contains("-b\n\\ No newline at end of file\n+b\n", diff);
    }

    [Fact]
    public void UnifiedDiff_SameText_IsEmpty_EvenWithDifferentLineBreakStyle()
    {
        Assert.Equal(string.Empty, UnifiedDiffWriter.Write("a.txt", "a\r\nb\r\n", "a\nb\n"));
        Assert.True(TextLines.SameIgnoringLineBreakStyle("a\r\nb\r\n", "a\nb\n"));
    }

    // ------------------------------------------------------------------ three-way merge

    [Fact]
    public void Merge_NonOverlappingChanges_IsClean()
    {
        ThreeWayMergeResult result = ThreeWayTextMerge.Merge("a\nb\nc\nd\ne\n", "a\nB\nc\nd\ne\n", "a\nb\nc\nd\nE\n");

        Assert.True(result.IsClean);
        Assert.Equal("a\nB\nc\nd\nE\n", result.MergedText);
    }

    [Fact]
    public void Merge_SameChangeOnBothSides_IsTakenOnce()
    {
        ThreeWayMergeResult result = ThreeWayTextMerge.Merge("a\nb\nc\n", "a\nb\nc\nd\n", "a\nb\nc\nd\n");

        Assert.True(result.IsClean);
        Assert.Equal("a\nb\nc\nd\n", result.MergedText);
    }

    [Fact]
    public void Merge_ClashingChanges_WritesConflictMarkers()
    {
        ThreeWayMergeResult result = ThreeWayTextMerge.Merge("a\nb\nc\n", "a\nSTAGED\nc\n", "a\nMINE\nc\n");

        Assert.False(result.IsClean);
        Assert.Equal(1, result.ConflictCount);
        Assert.Equal(
            "a\n<<<<<<< " + ThreeWayTextMerge.CurrentLabel + "\nMINE\n||||||| " + ThreeWayTextMerge.BaseLabel + "\nb\n=======\nSTAGED\n>>>>>>> " + ThreeWayTextMerge.StagedLabel + "\nc\n",
            result.MergedText);
    }

    [Fact]
    public void Merge_KeepsTheCurrentFilesWindowsLineBreaks()
    {
        ThreeWayMergeResult result = ThreeWayTextMerge.Merge("a\r\nb\r\n", "a\r\nb\r\nc\r\n", "z\r\na\r\nb\r\n");

        Assert.True(result.IsClean);
        Assert.Equal("z\r\na\r\nb\r\nc\r\n", result.MergedText);
    }

    [Fact]
    public void Merge_FileAddedOnBothSidesDifferently_IsAConflict()
    {
        ThreeWayMergeResult result = ThreeWayTextMerge.Merge(null, "staged\n", "mine\n");

        Assert.False(result.IsClean);
        Assert.Contains("mine", result.MergedText);
        Assert.Contains("staged", result.MergedText);
    }

    // ------------------------------------------------------------------ plan parsing and prompts

    [Fact]
    public void PlanParser_ReadsJsonArrayInsideProse()
    {
        string reply = "Here is the plan:\n```json\n[{\"path\":\"src/App.cs\",\"action\":\"modify\",\"reason\":\"add command\"},{\"file\":\"./docs/x.md\",\"op\":\"create\"},{\"path\":\"../outside.txt\",\"action\":\"create\"}]\n```";

        IReadOnlyList<PlannedFileChange> plan = StagedPlanParser.Parse(reply);

        Assert.Equal(2, plan.Count);
        Assert.Equal(new PlannedFileChange("src/App.cs", PlannedChangeAction.Modify, "add command"), plan[0]);
        Assert.Equal(new PlannedFileChange("docs/x.md", PlannedChangeAction.Create, string.Empty), plan[1]);
    }

    [Fact]
    public void PlanParser_ReadsLinesWhenThereIsNoJson()
    {
        IReadOnlyList<PlannedFileChange> plan = StagedPlanParser.Parse("1. MODIFY `src/my-file.cs` - fix the bug\n- Create: docs/notes.md: explain\nDELETE old.txt\nrandom text");

        Assert.Equal(3, plan.Count);
        Assert.Equal(new PlannedFileChange("src/my-file.cs", PlannedChangeAction.Modify, "fix the bug"), plan[0]);
        Assert.Equal(new PlannedFileChange("docs/notes.md", PlannedChangeAction.Create, "explain"), plan[1]);
        Assert.Equal(PlannedChangeAction.Delete, plan[2].Action);
    }

    [Theory]
    [InlineData("C:/Windows/x.cs")]
    [InlineData("/etc/passwd")]
    [InlineData("a/../../b.cs")]
    [InlineData(".git/config")]
    [InlineData(".maswadda/review.md")]
    [InlineData("")]
    public void PlanParser_RejectsUnsafePaths(string path) => Assert.Null(StagedPlanParser.NormalizePath(path));

    [Fact]
    public void ExtractCode_TakesTheLargestFence_OrTheRestOfAnUnterminatedOne()
    {
        Assert.Equal("full\ncode\n", StagedWriterPrompts.ExtractCode("Use `x`:\n```\nx\n```\nThen:\n```csharp\nfull\ncode\n```\nDone."));
        Assert.Equal("partial code\n", StagedWriterPrompts.ExtractCode("```cs\npartial code"));
        Assert.Equal("int x = 1;\n", StagedWriterPrompts.ExtractCode("Here is the code:\nint x = 1;"));
    }

    [Fact]
    public void Fence_IsLongerThanAnyBacktickRunInside() =>
        Assert.Equal("````", StagedWriterPrompts.Fence("text ``` inside"));

    [Theory]
    [InlineData(".env", null, true)]
    [InlineData("config/.env.production", null, true)]
    [InlineData(".env.example", null, false)]
    [InlineData("certs/site.pfx", null, true)]
    [InlineData("src/Program.cs", "var x = 1;", false)]
    [InlineData("appsettings.json", "{\"ConnectionStrings\":{\"Db\":\"Server=.;Password=hunter2secret;\"}}", true)]
    [InlineData("appsettings.json", "{\"Password\": \"${DB_PASSWORD}\"}", false)]
    [InlineData("deploy.txt", "-----BEGIN RSA PRIVATE KEY-----\nabc", true)]
    public void CredentialDetector_FlagsSecretsByNameOrContent(string path, string? content, bool flagged) =>
        Assert.Equal(flagged, CredentialFileDetector.Detect(path, content) is not null);

    [Fact]
    public void ReviewPrompt_IsOneLineWithoutAnyLineBreak()
    {
        string prompt = ClaudeReviewPrompt.Build();

        Assert.Contains(".maswadda/review.md", prompt);
        Assert.DoesNotContain('\r', prompt);
        Assert.DoesNotContain('\n', prompt);
        Assert.Equal("a b c", ClaudeReviewPrompt.ToSingleLine("a\r\nb\n\tc\r"));
    }

    // ------------------------------------------------------------------ Claude Code detection

    [Fact]
    public void ScreenDetector_RecognisesTrustQuestionReadyBoxAndMissingCommand()
    {
        const string trust = "PS C:\\stage> claude\n────────────────────────────────────────\n Trust this folder?\n C:\\stage\n ❯ No, exit\n   Yes, I trust this folder\n enter to confirm · esc to cancel";
        const string ready = " ▐▛███▛█   Claude Code v2.1.357\n                 *       ✻\n────────────────────────────────────────────────────────────\n❯ Try \"edit <filepath> to…\"\n────────────────────────────────────────────────────────────\n  ⏵⏵ auto mode on";
        const string missing = "PS C:\\stage> claude\nclaude : The term 'claude' is not recognized as the name of a cmdlet";

        Assert.Equal(ClaudeScreenState.TrustPrompt, ClaudeScreenDetector.Detect(trust));
        Assert.Equal(ClaudeScreenState.TrustPrompt, ClaudeScreenDetector.Detect("──────────\n Trust this repository?\n ❯ No, exit\n   Yes, I trust this repository"));
        Assert.Equal(ClaudeScreenState.Ready, ClaudeScreenDetector.Detect(ready));
        Assert.Equal(ClaudeScreenState.CommandNotFound, ClaudeScreenDetector.Detect(missing));
        Assert.Equal(ClaudeScreenState.Starting, ClaudeScreenDetector.Detect("PS C:\\stage> claude"));
        Assert.Equal(ClaudeScreenState.Starting, ClaudeScreenDetector.Detect("PS C:\\stage> "));
    }

    [Fact]
    public void CliLocator_FindsClaudeOnPathThenInKnownFolders()
    {
        var env = new Dictionary<string, string?>
        {
            ["PATH"] = @"C:\Tools;C:\Bin",
            ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD",
            ["USERPROFILE"] = @"C:\Users\me"
        };

        ClaudeCliLocation? onPath = ClaudeCliLocator.Find(n => env.GetValueOrDefault(n), p => p == @"C:\Bin\claude.cmd");
        ClaudeCliLocation? known = ClaudeCliLocator.Find(n => env.GetValueOrDefault(n), p => p == @"C:\Users\me\.local\bin\claude.exe");
        ClaudeCliLocation? missing = ClaudeCliLocator.Find(n => env.GetValueOrDefault(n), _ => false);

        Assert.Equal(new ClaudeCliLocation(@"C:\Bin\claude.cmd", OnPath: true), onPath);
        Assert.Equal(new ClaudeCliLocation(@"C:\Users\me\.local\bin\claude.exe", OnPath: false), known);
        Assert.Null(missing);
    }

    [Fact]
    public void ChangedLines_AreTheNewOrEditedLinesOfTheLaterText()
    {
        IReadOnlySet<int> lines = StagedWritingSession.ChangedLines("a\nb\nc\n", "a\nB\nc\nd\n");

        Assert.Equal(new[] { 2, 4 }, lines.OrderBy(l => l));
    }
}
