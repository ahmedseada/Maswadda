using System.Diagnostics;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Proposals;
using Maswadda.Application.Ports;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Proposals;

/// <summary>Opt-in (MASWADDA_REAL_MODELS_DIR): the steps a real chat model proposes, in English and Arabic.</summary>
[Trait("Category", "RealModels")]
public sealed class RealModelTaskStepsTests(ITestOutputHelper output)
{
    private static readonly (string Task, string Context)[] Tasks =
    [
        ("Plan the team dinner", "Office"),
        ("Move the website to the new server", "Work"),
        ("Renew my passport", ""),
        ("تنظيم رحلة عائلية إلى الإسكندرية", "المنزل"),
        ("تجهيز عرض المبيعات للعميل الجديد", "العمل")
    ];

    [Theory]
    [InlineData("Qwen3-0.6B")]
    [InlineData("Qwen3-1.7B")]
    public async Task Steps_OfFiveTasks(string model)
    {
        await using ProposalAi? ai = await ProposalAi.CreateRealAsync(model);
        if (ai is null)
        {
            return;
        }

        int answered = 0;
        foreach ((string task, string context) in Tasks)
        {
            var watch = Stopwatch.StartNew();
            var service = new Recorded(ai.Context);
            AiResult<IReadOnlyList<string>> result = await service.ProposeStepsAsync(task, context);
            answered += result.IsSuccess ? 1 : 0;
            output.WriteLine($"{model} | {task} | {watch.Elapsed.TotalSeconds:0.0} s | {(result.IsSuccess ? string.Join(" / ", result.Value!) : result.Message)}");
            output.WriteLine($"   raw: {string.Join(" || ", service.Chat!.Replies).ReplaceLineEndings(" ")}");
        }

        Assert.True(answered >= 4, $"{answered} of {Tasks.Length} tasks got steps");
    }

    private sealed class Recorded(IdrakAiContext ai) : IdrakTaskStepsService(ai)
    {
        public ScriptedChat? Chat { get; private set; }

        protected override async Task<ProposalChat> OpenAsync(AiRun run) => Chat = new ScriptedChat([], real: await base.OpenAsync(run));
    }
}
