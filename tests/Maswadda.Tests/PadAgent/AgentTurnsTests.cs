using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Text;
using Idrak.Text.Generation;
using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Tests.Ai;
using Maswadda.Tests.WritingHelp;
using Xunit;

namespace Maswadda.Tests.PadAgent;

/// <summary>The model of the agent and the one of the chat are never in the memory together, with tiny real models in the app's own host.</summary>
[Trait("Category", "Ai")]
public sealed class AgentTurnsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaTurns_").FullName;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheAgentsModel_LeavesForTheChats_AndComesBack(bool isSame)
    {
        await using IdrakServices services = await IdrakServices.CreateAsync(null);
        ISettingsService settings = services.Get<ISettingsService>();
        await settings.SaveAsync(settings.Current with { AiDevice = "cpu" });
        IdrakModelHost host = services.Get<IdrakModelHost>();
        string agent = Tiny("agent"), chat = isSame ? agent : Tiny("chat");
        var said = new List<string?>();
        int leases = 0;
        using (var turns = new AgentTurns(() => { leases++; return host.LeaseTextAsync(agent); }, ct => host.UnloadOtherTextModelsAsync(agent, ct), new AgentStages(said.Add)))
        {
            await turns.LoadAsync();
            Conversation conversation = Conversation.For(turns).Options(new GenerationOptions { NumPredict = 3 }).Build();
            await SayAsync(conversation);
            Assert.Equal(["agent"], Loaded());

            turns.LetGo(keepsModel: isSame);
            Assert.True(turns.Count("one two") > 0);
            if (!isSame)
            {
                await host.UnloadOtherTextModelsAsync(chat);
                Assert.Empty(Loaded());
            }

            using (await host.LeaseTextAsync(chat))
            {
                Assert.Equal([isSame ? "agent" : "chat"], Loaded());
            }

            await SayAsync(conversation); // the same conversation goes on
            Assert.Equal(["agent"], Loaded());
            Assert.Equal(isSame ? 1 : 2, leases);
        }

        await host.UnloadAllModelsAsync();
        Assert.Empty(Loaded());
        Assert.Null(said[^1]);

        string[] Loaded() => [.. host.GetLoadedModels().Select(m => m.Name)];
    }

    private static async Task SayAsync(Conversation conversation)
    {
        await foreach (ChatDelta _ in conversation.StreamAsync("one two"))
        {
        }

        Assert.NotNull(conversation.LastReply);
    }

    private string Tiny(string name)
    {
        string folder = Path.Combine(_root, name);
        PretrainedModel.Create(
            folder, new DecoderSpec { Vocabulary = 100, Dim = 32, Layers = 2, Heads = 4, KvHeads = 2, HeadDim = 8, FfDim = 64, MaxPositions = 512, Rope = new RopeSettings(10000f), NormEpsilon = 1e-6f, QkNorm = true },
            "Qwen3ForCausalLM", new ModelFiles { Tokenizer = RepeatStopTests.WriteTokenizer(_root) },
            new CreateOptions { Families = IdrakFamilies.Text, ChatTemplateReader = JinjaChatTemplate.Reader, Device = Device.Cpu, Seed = 3 }).Dispose();
        return folder;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
