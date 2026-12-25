using System.Diagnostics;
using Maswadda.Application.Ai;
using Maswadda.Application.CodeHelp;
using Maswadda.Application.Ports;
using Maswadda.Tests.Proposals;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Git;

/// <summary>Opt-in (MASWADDA_REAL_MODELS_DIR): a real model writes the message of the Git window (C9). Only the staged file may be in it.</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelStagedMessageTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    [InlineData("Qwen2.5-Coder-7B")]
    [InlineData("Qwen3-8B")]
    public async Task TheMessage_IsAboutTheStagedFileOnly(string model)
    {
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model, AiModelSlot.CodeHelp);
        if (ai is null)
        {
            return;
        }

        using var repo = new GitSandbox();
        repo.Write("src/Client.cs", "public class Client\n{\n    private const int TimeoutSeconds = 30;\n\n    public string Get(string url) => Send(url, TimeoutSeconds);\n}\n");
        repo.Commit("bank.py", "class Account:\n    def withdraw(self, amount):\n        self.balance -= amount\n", "first");
        repo.Write("src/Client.cs", "public class Client\n{\n    private const int TimeoutSeconds = 60;\n\n    public string Get(string url) => Send(url, TimeoutSeconds);\n}\n");
        repo.Git("add", "src/Client.cs");
        repo.Write("bank.py", "class Account:\n    def withdraw(self, amount):\n        if amount > self.balance:\n            raise ValueError(\"not enough money\")\n        self.balance -= amount\n");

        var watch = Stopwatch.StartNew();
        FolderChanges changes = (await repo.Reader.ReadAsync(repo.Path, stagedOnly: true)).Value!;
        AiResult<ChangeSummary> result = await ai.Get<ICodeHelpPort>().SummarizeChangesAsync(changes);
        output.WriteLine($"{model} | {watch.Elapsed.TotalSeconds:0.0} s | {result.Message}{result.Value?.CommitMessage}");

        Assert.True(result.IsSuccess, result.Message);
        Assert.Contains("client", result.Value!.CommitMessage, StringComparison.OrdinalIgnoreCase); // what it says about it is in the output
        Assert.All(new[] { "bank", "withdraw", "balance", "money" }, word => Assert.DoesNotContain(word, result.Value.CommitMessage, StringComparison.OrdinalIgnoreCase));
    }
}
