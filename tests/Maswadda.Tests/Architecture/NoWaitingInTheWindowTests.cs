using System.Text.RegularExpressions;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Architecture;

/// <summary>
/// The owner's rule: nothing may ever stall or hang the window. Code of the app never sleeps and never waits for a task; it
/// awaits. The list is exact: a new place fails, and so does an entry that is no longer true.
/// </summary>
[Trait("Category", "Architecture")]
public sealed partial class NoWaitingInTheWindowTests
{
    private static readonly Dictionary<string, (int Count, string Why)> Allowed = new()
    {
        ["Services/QuickDisk.cs"] = (2, "waits 30 ms at most (200 ms for a disk of this computer), once for a drive that is slow; the result is read when it is there"),
        ["Emoji/EmojiPictures.cs"] = (1, "only while a pad is exported as a picture, which needs every emoji drawn"),
        ["Sharing/SharingHost.cs"] = (1, "the app ends: guests get up to 2 seconds of goodbye"),
        ["StagedWriting/StagedChangesWindow.xaml.cs"] = (1, "the app ends: the draft folder gets up to 3 seconds to be deleted"),
        ["Services/MermaidRenderService.cs"] = (1, "a field called Result, not a task"),
        ["Validation/ValidationBadgeStore.cs"] = (1, "a property called Result, not a task"),
        ["Validation/ValidationPanelViewModel.cs"] = (3, "a property called Result, not a task"),
        ["Validation/ValidationResultCardView.cs"] = (1, "a property called Result, not a task"),
        ["Elements/Code/CodeElement.File.cs"] = (2, "a property called Result, not a task"),
        ["ViewModels/CanvasItemViewModel.Format.cs"] = (2, "a property called Result, not a task"),
        ["ViewModels/AiWorkbenchViewModel.cs"] = (1, "read only when the task has ended")
    };

    [Fact]
    public void AppCode_NeverSleepsOrWaitsForATask()
    {
        string root = RepoPaths.File("src/Maswadda.App");
        var found = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            string name = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (name.StartsWith("obj/", StringComparison.Ordinal) || name.StartsWith("bin/", StringComparison.Ordinal))
            {
                continue;
            }

            int count = File.ReadLines(file).Where(line => !line.TrimStart().StartsWith("//", StringComparison.Ordinal)).Sum(line => Waits().Count(line));
            if (count > 0)
            {
                found[name] = count;
            }
        }

        Assert.Equal(
            Allowed.Select(a => $"{a.Key}: {a.Value.Count}").Order(StringComparer.Ordinal),
            found.Select(f => $"{f.Key}: {f.Value}").Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Thread.Sleep(20);", 1)]
    [InlineData("var x = LoadAsync().Result;", 1)]
    [InlineData("LoadAsync().GetAwaiter().GetResult();", 1)]
    [InlineData("task.Wait(100);", 1)]
    [InlineData("Task.WaitAll(a, b);", 1)]
    [InlineData("await Task.Delay(20);", 0)]
    [InlineData("var r = op.Results;", 0)]
    public void TheRuleSeesEveryWayToWait(string line, int count) => Assert.Equal(count, Waits().Count(line));

    // A wait on an event of a watching thread (_stopped.Wait) reads the same as a wait for a task, so those are written with
    // WaitOne or on a thread of their own, in a file of the list.
    [GeneratedRegex(@"\bThread\.Sleep\(|(?<!_stopped)\.Wait\(|\.Result\b|\.GetResult\(\)|\bTask\.Wait(All|Any)\(")]
    private static partial Regex Waits();
}
