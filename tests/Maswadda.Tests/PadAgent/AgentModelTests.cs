using Maswadda.Ai.Idrak;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.PadAgent;
using Maswadda.Application.Ports;
using Maswadda.Tests.Ai;
using Maswadda.Tests.CodeHelp;
using Maswadda.Tests.Proposals;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.PadAgent;

/// <summary>The pad agent's own model (R5), and how a model that was trained here is found and called.</summary>
[Trait("Category", "Ai")]
public sealed class AgentModelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaAgentModel_").FullName;

    [Fact]
    public void TheChatModelIsUsed_UntilTheUserChoosesOneForTheAgent()
    {
        string small = Model("Qwen3-0.6B"), big = Model("Qwen3-4B");
        Model("Qwen2.5-Coder-7B-Instruct");
        AppSettings chat = ModelSlotBindings.With(AppSettings.Default, ModelSlotBindings.Chat, big);

        Assert.Equal(AiModelSlot.PadAgent, AiFeatureCatalog.Get(AiFeatureId.PadAgent).Slot);
        SlotResolution untouched = Locator(chat).Resolve(AiModelSlot.PadAgent);
        Assert.Equal(big, untouched.Chosen!.Path);
        Assert.Equal(new[] { small, big }.Order(), untouched.Candidates.Select(m => m.Path).Order()); // no coder

        IdrakModelLocator own = Locator(ModelSlotBindings.With(chat, ModelSlotBindings.PadAgent, small));
        Assert.Equal((small, big), (own.Resolve(AiModelSlot.PadAgent).Chosen!.Path, own.FindChatModel()!.Path));
    }

    [Theory]
    [InlineData("Maswadda Functions 1.7B", "Maswadda Functions 1.7B")]
    [InlineData("function-model-1.7b/merged", "function-model-1.7b")]
    [InlineData("My Model/Final", "My Model")]
    [InlineData("Qwen/Qwen3-1.7B/70d244cc86ccca08cf5af4e1e306ecf908b1ad5e", "Qwen/Qwen3-1.7B")]
    public void AFolderThatSaysNothing_TakesTheNameOfTheOneAbove(string folder, string name)
    {
        string path = Model(folder);
        Assert.Equal((name, path), Assert.Single(Locator(AppSettings.Default).DiscoverInstalledModels().Select(m => (m.Name, m.Path))));
        Assert.Equal(name.Split('/')[^1], ModelNames.Of(path + Path.DirectorySeparatorChar));
    }

    [Fact]
    public async Task ALinkToAFolder_IsFound_AndRemovingItKeepsTheFiles()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync(withModel: false);
        string real = Path.Combine(Directory.CreateTempSubdirectory("MaswaddaTrained_").FullName, "merged");
        try
        {
            Model(real);
            await File.WriteAllTextAsync(Path.Combine(_root, "note.txt"), "An emptied folder goes too.");
            string link = Path.Combine(_root, "Maswadda Functions 1.7B");
            using (var made = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, real]) { CreateNoWindow = true, RedirectStandardOutput = true })!)
            {
                await made.WaitForExitAsync();
            }

            ISettingsService settings = ai.Get<ISettingsService>();
            await settings.SaveAsync(settings.Current with { IdrakModelsDirectory = _root });
            ai.Get<IdrakAiOptions>().DownloadCacheFolder = _root; // a folder whose models the app may delete
            InstalledModelInfo found = Assert.Single(ai.Get<IAiModelSetupPort>().GetInstalledModels());
            Assert.Equal("Maswadda Functions 1.7B", found.Name);

            AiResult<string> removed = await ai.Get<IAiModelSetupPort>().RemoveAsync(found.Path);
            Assert.True(removed.IsSuccess, removed.Message);
            Assert.False(Directory.Exists(link));
            Assert.Equal(2, Directory.GetFiles(real).Length);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(real)!, recursive: true);
        }
    }

    [Fact]
    public void WhatWasMeasured_IsSaidExactly_AndNothingElse()
    {
        Assert.Contains("193 of 223", FunctionModelTrials.Of("Maswadda Functions 1.7B"), StringComparison.Ordinal);
        Assert.Contains("11 of 20", FunctionModelTrials.Of("function-model-1.7b"), StringComparison.Ordinal);
        Assert.Contains("170 of 223", FunctionModelTrials.Of("Qwen3-8B-Q4_K_M"), StringComparison.Ordinal);
        Assert.Contains("114 of 223", FunctionModelTrials.Of("Qwen/Qwen3-1.7B"), StringComparison.Ordinal);
        Assert.Contains("78 of 223", FunctionModelTrials.Of("Qwen/Qwen3-0.6B"), StringComparison.Ordinal);
        Assert.Equal("not tested", FunctionModelTrials.Of("Qwen3-1.7B-Q4_K_M")); // another weight format is another model
    }

    [Fact]
    public void EveryModelToGet_SaysItsSizeAndLicence_AndIsOfferedOnce()
    {
        RecommendedModel[] all = [.. RecommendedModels.ChatModels];
        Assert.Equal(all.Length, all.Select(m => m.Key).Distinct().Count());
        Assert.Equal(all.Length, all.Select(m => m.DownloadId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(all, m => Assert.True(m is { ApproxDownloadBytes: > 0, Parameters: > 0, License.Length: > 0, Purpose.Length: > 0 }, m.Key));
        Assert.DoesNotContain(all, m => m.File?.Contains("-of-", StringComparison.Ordinal) == true);
        Assert.True(all.Min(m => m.ApproxDownloadBytes) < 1L << 30 && all.Max(m => m.ApproxDownloadBytes) > 100L << 30); // tiny to very large
        Assert.All(all, m => Assert.Same(m, RecommendedModels.Find(m.Key)));
    }

    [Fact]
    public async Task AnInstalledModel_IsNotOfferedAgain_AndTheStarterListStaysShort()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync(withModel: false);
        ISettingsService settings = ai.Get<ISettingsService>();
        await settings.SaveAsync(settings.Current with { IdrakModelsDirectory = _root });
        IAiModelSetupPort setup = ai.Get<IAiModelSetupPort>();
        Assert.Contains(setup.GetMoreChatModels(), m => m.Key == "qwen3-4b");
        Assert.DoesNotContain(setup.GetRecommendedModels(), m => m.Key == "qwen3-4b");

        Model("Qwen/Qwen3-4B/70d244cc86ccca08cf5af4e1e306ecf908b1ad5e");
        setup.Refresh();
        Assert.DoesNotContain(setup.GetMoreChatModels(), m => m.Key == "qwen3-4b");
        Assert.Contains(setup.GetMoreChatModels(), m => m.Key == "qwen3-4b-q4");
    }

    [Fact]
    public async Task APartOfASplitModel_IsRefusedBeforeTheDownload()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync(withModel: false);
        AiResult<string> result = await ai.Get<IIdrakModelCatalogPort>().FetchModelAsync("owner/name/big-Q4_K_M-00001-of-00003.gguf");
        Assert.False(result.IsSuccess);
        Assert.Contains("one part", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Settings_KeepsOneModelForThePadAgent_AndSameAsChatAtFirst()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        IAiModelSetupPort setup = System.Reflection.DispatchProxy.Create<IAiModelSetupPort, CodeHelpModelTests.SetupProxy>();
        var listing = new App.ViewModels.Ai.ChatModelListing(new Presentation.ChatModelChoiceTests.Installed(Presentation.ChatModelChoiceTests.Small));
        using var vm = new AiModelsSetupViewModel(setup, h.Settings, h.Bus, h.Main.Notifications, models: listing);
        await vm.RefreshAsync();
        await Eventually.TrueAsync(() => vm.PadAgentModel.Options.Count == 2);
        Assert.Equal("Same as chat", vm.PadAgentModel.Selected.Label);

        vm.PadAgentModel.Selected = vm.PadAgentModel.Options[1];
        await Eventually.TrueAsync(() => ModelSlotBindings.TryGetPath(h.Settings.Current, ModelSlotBindings.PadAgent) == Presentation.ChatModelChoiceTests.Small.Id);
        await vm.RefreshAsync();
        Assert.Equal(Presentation.ChatModelChoiceTests.Small.Id, vm.PadAgentModel.SelectedPath);
        vm.PadAgentModel.Selected = vm.PadAgentModel.Options[0];
        await Eventually.TrueAsync(() => ModelSlotBindings.TryGetPath(h.Settings.Current, ModelSlotBindings.PadAgent) is null);
    }

    private IdrakModelLocator Locator(AppSettings settings)
    {
        var options = new IdrakAiOptions { SearchIdrakCaches = false };
        options.ExtraRoots.Add(_root);
        return new IdrakModelLocator(new FakeSettingsService(settings), NullLogger<IdrakModelLocator>.Instance, options, new FakeArchitectureCatalog());
    }

    private string Model(string name)
    {
        string folder = Directory.CreateDirectory(Path.GetFullPath(Path.Combine(_root, name))).FullName;
        File.WriteAllText(Path.Combine(folder, "config.json"), """{"architectures":["Qwen3ForCausalLM"]}""");
        File.WriteAllBytes(Path.Combine(folder, "model.safetensors"), new byte[64]);
        return folder;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
