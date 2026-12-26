using System.Diagnostics;
using Maswadda.App.Validation;
using Maswadda.Application.Ai;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Ports;
using Maswadda.Application.Validation;
using Maswadda.Tests.Proposals;
using Maswadda.Tests.Validation;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.CodeHelp;

/// <summary>
/// Opt-in (MASWADDA_REAL_MODELS_DIR): a real model tells what changed in a small repository (C9). A file is right when its
/// summary names what changed there; the texts are printed, because the words alone do not show a wrong claim.
/// </summary>
[Trait("Category", "RealModels")]
public sealed class RealModelWhatChangedTests(ITestOutputHelper output)
{
    private static readonly (string Path, string? Before, string After, string[][] Words)[] Files =
    [
        ("src/Client.cs", """
            public class Client
            {
                private const int TimeoutSeconds = 30;

                public string Get(string url) => Send(url, TimeoutSeconds);
            }
            """, """
            public class Client
            {
                private const int TimeoutSeconds = 60;

                public string Get(string url) => Send(url, TimeoutSeconds);
            }
            """, [["timeout"], ["60"]]),
        ("bank.py", """
            class Account:
                def __init__(self):
                    self.balance = 0

                def withdraw(self, amount):
                    self.balance -= amount
            """, """
            class Account:
                def __init__(self):
                    self.balance = 0

                def withdraw(self, amount):
                    if amount > self.balance:
                        raise ValueError("not enough money")
                    self.balance -= amount
            """, [["withdraw", "amount"], ["error", "raise", "balance", "enough"]]),
        ("دليل.md", null, """
            # دليل الاستخدام

            شغّل البرنامج ثم اختر ملف الصور. تحفظ النتيجة في مجلد «النتائج».
            """, [["guide", "instruction", "manual", "how to", "run", "usage", "document"], ["image", "photo", "picture", "result", "program"]]),
        ("src/Names.cs", "public static class Names\n{\n    public static string Clean(string name) => name.Trim();\n\n    public static string Old(string name) => name;\n}\n",
            "public static class Names\n{\n    public static string Clean(string name) => name.Trim().ToLowerInvariant();\n}\n", [["lower", "clean"], ["remov", "delet", "no longer"]])
    ];

    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen2.5-Coder-7B")]
    [InlineData("Qwen3-8B")]
    public async Task TheChanges_OfASmallRepository(string model)
    {
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model, AiModelSlot.CodeHelp);
        if (ai is null || !TestGit.IsAvailable)
        {
            return;
        }

        using var repo = new TempFolder("MswChangedReal");
        TestGit.InitRepository(repo.Path);
        foreach ((string path, string? before, _, _) in Files.Where(f => f.Before is not null))
        {
            repo.Write(path, before!);
        }

        TestGit.CommitAll(repo.Path);
        foreach ((string path, _, string after, _) in Files)
        {
            repo.Write(path, after);
        }

        repo.Write(".env", "TOKEN=1");

        var watch = Stopwatch.StartNew();
        FolderChanges changes = (await new FolderChangesReader(new ProcessSandboxedCommandRunner(CommandAllowlist.Default) { RunsAtLowPriority = false }).ReadAsync(repo.Path)).Value!;
        double reading = watch.Elapsed.TotalSeconds;
        var written = new Written();
        AiResult<ChangeSummary> result = await ai.Get<ICodeHelpPort>().SummarizeChangesAsync(changes, written);
        output.WriteLine($"{model} | git {reading:0.0} s, all {watch.Elapsed.TotalSeconds:0.0} s | {result.Message}\n{(result.IsSuccess ? ChangeCardText.Write(result.Value!) : written.Last)}");

        Assert.True(result.IsSuccess, result.Message);
        int right = 0;
        foreach ((string path, _, _, string[][] words) in Files)
        {
            string said = result.Value!.Files.Single(f => f.File.Path == path).Text;
            bool good = words.All(any => any.Any(w => said.Contains(w, StringComparison.OrdinalIgnoreCase)));
            right += good ? 1 : 0;
            output.WriteLine($"{model} | {path} | {(good ? "RIGHT" : "WRONG")}");
        }

        string first = result.Value!.CommitMessage.Split('\n')[0];
        output.WriteLine($"{model}: {right} of {Files.Length} files right; first line of the commit message has {first.Length} characters");
        Assert.Contains(result.Value.LeftOut, l => l.StartsWith(".env", StringComparison.Ordinal));
    }

    /// <summary>A change of 1,500 lines: every question is as long as the context lets it be.</summary>
    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen2.5-Coder-7B")]
    [InlineData("Qwen3-8B")]
    public async Task ALongChange(string model)
    {
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model, AiModelSlot.CodeHelp);
        if (ai is null)
        {
            return;
        }

        string change = string.Join('\n', Enumerable.Range(1, 1500).Select(i => $"+    prices[{i}] = {i * 10}; // new price of article {i}"));
        var written = new Written();
        var watch = Stopwatch.StartNew();
        AiResult<ChangeSummary> result = await ai.Get<ICodeHelpPort>().SummarizeChangesAsync(new FolderChanges([new FileChange("Prices.cs", FileChangeKind.Modified, change)], []), written);

        output.WriteLine($"{model} | {watch.Elapsed.TotalSeconds:0.0} s | {result.Message}\n{(result.IsSuccess ? ChangeCardText.Write(result.Value!) : written.Last)}");
        Assert.True(result.IsSuccess, result.Message);
        Assert.Contains("only the first 4 of", Assert.Single(result.Value!.LeftOut), StringComparison.Ordinal);
    }

    /// <summary>What was written so far, to see where a run stopped.</summary>
    private sealed class Written : IProgress<string>
    {
        public string Last { get; private set; } = string.Empty;

        public void Report(string value) => Last = value;
    }
}
