using Maswadda.Ai.Idrak;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Tests.Ai;
using Maswadda.Tests.Proposals;
using Maswadda.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.CodeHelp;

/// <summary>The model of the code helpers: the chat model until the user chooses another chat or coder model.</summary>
[Trait("Category", "Ai")]
public sealed class CodeHelpModelTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MaswaddaCodeHelp_").FullName;

    [Fact]
    public void TheChatModelIsUsed_UntilTheUserChoosesACoderModel_AndNoOtherFeatureChanges()
    {
        string small = Model("Qwen3-0.6B");
        string big = Model("Qwen3-4B");
        string coder = Model("Qwen2.5-Coder-7B-Instruct");
        AppSettings chat = ModelSlotBindings.With(AppSettings.Default, ModelSlotBindings.Chat, big);

        SlotResolution untouched = Locator(chat).Resolve(AiModelSlot.CodeHelp);
        Assert.Equal(big, untouched.Chosen!.Path);
        Assert.Equal(new[] { small, big, coder }.Order(), untouched.Candidates.Select(m => m.Path).Order());

        IdrakModelLocator chosen = Locator(ModelSlotBindings.With(chat, ModelSlotBindings.CodeHelp, coder));
        Assert.Equal(coder, chosen.Resolve(AiModelSlot.CodeHelp).Chosen!.Path);
        Assert.Equal((big, coder), (chosen.FindChatModel()!.Path, chosen.FindCodingModel()!.Path)); // the Checker and C1

        Directory.Delete(coder, recursive: true); // a chosen model that is gone
        Assert.Equal(big, Locator(ModelSlotBindings.With(chat, ModelSlotBindings.CodeHelp, coder)).Resolve(AiModelSlot.CodeHelp).Chosen!.Path);
    }

    [Fact]
    public void WithOnlyACoderModel_ItIsUsed()
    {
        string coder = Model("Qwen2.5-Coder-7B-Instruct");

        Assert.Equal(coder, Locator(AppSettings.Default).Resolve(AiModelSlot.CodeHelp).Chosen!.Path);
        Assert.Null(Locator(AppSettings.Default).FindChatModel());
    }

    [Fact]
    public async Task ACoderModelChosenHere_CanStillBeChosenForCodeCompletion()
    {
        await using ProposalAi ai = await ProposalAi.CreateAsync();
        ISettingsService settings = ai.Get<ISettingsService>();
        Model("A-Coder-0.5B");
        string big = Model("B-Coder-7B");
        await settings.SaveAsync(ModelSlotBindings.With(settings.Current with { IdrakModelsDirectory = _root }, ModelSlotBindings.CodeHelp, big));

        IReadOnlyList<InstalledModelInfo> installed = ai.Get<IAiModelSetupPort>().GetInstalledModels();

        Assert.Equal([("A-Coder-0.5B", true), ("B-Coder-7B", false)], installed.Select(m => (m.Name, m.IsInUse)).Order());
    }

    [Fact]
    public async Task Settings_OffersEveryUsableChatAndCoderModel_AndKeepsTheChoice()
    {
        await using PadWorkspaceHarness h = await PadWorkspaceHarness.CreateAsync();
        IAiModelSetupPort setup = System.Reflection.DispatchProxy.Create<IAiModelSetupPort, SetupProxy>();
        using var vm = new AiModelsSetupViewModel(setup, h.Settings, h.Bus, h.Main.Notifications);

        await vm.RefreshAsync();
        SlotDeviceRow row = Assert.Single(vm.CodeHelpModel);
        Assert.Equal(["The chat model (default)", "Qwen3-0.6B", "Qwen2.5-Coder-7B"], row.Options.Select(o => o.Label.Split(" · ")[0]));
        Assert.Equal(string.Empty, row.Selected!.Value);

        row.Selected = row.Options[2];
        Assert.Equal(@"D:\m\coder", ModelSlotBindings.TryGetPath(h.Settings.Current, ModelSlotBindings.CodeHelp));
        await vm.RefreshAsync();
        Assert.Equal(@"D:\m\coder", Assert.Single(vm.CodeHelpModel).Selected!.Value);

        vm.CodeHelpModel[0].Selected = vm.CodeHelpModel[0].Options[0];
        Assert.Null(ModelSlotBindings.TryGetPath(h.Settings.Current, ModelSlotBindings.CodeHelp));
    }

    private IdrakModelLocator Locator(AppSettings settings)
    {
        var options = new IdrakAiOptions { SearchIdrakCaches = false };
        options.ExtraRoots.Add(_root);
        return new IdrakModelLocator(new FakeSettingsService(settings), NullLogger<IdrakModelLocator>.Instance, options, new FakeArchitectureCatalog());
    }

    private string Model(string name)
    {
        string folder = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        File.WriteAllText(Path.Combine(folder, "config.json"), """{"architectures":["Qwen3ForCausalLM"]}""");
        File.WriteAllBytes(Path.Combine(folder, "model.safetensors"), new byte[64]);
        return folder;
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>Four installed models; every other list is empty.</summary>
    public class SetupProxy : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IAiModelSetupPort.GetMachineProfile) => new MachineProfileInfo(8, 1L << 34, 1L << 33, "CPU", 4, []),
            nameof(IAiModelSetupPort.GetInstalledModels) => (IReadOnlyList<InstalledModelInfo>)
            [
                Installed("Qwen3-0.6B", @"D:\m\chat", AiModelSlot.Chat, true),
                Installed("Qwen2.5-Coder-7B", @"D:\m\coder", AiModelSlot.Coder, true),
                Installed("Broken", @"D:\m\broken", AiModelSlot.Chat, false),
                Installed("whisper", @"D:\m\whisper", AiModelSlot.Speech, true)
            ],
            _ when method.ReturnType == typeof(string) => "auto",
            _ when method.ReturnType.IsGenericType && method.ReturnType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>) =>
                Array.CreateInstance(method.ReturnType.GetGenericArguments()[0], 0),
            _ => null
        };

        private static InstalledModelInfo Installed(string name, string path, AiModelSlot slot, bool usable) =>
            new(name, path, slot, "Qwen3ForCausalLM", 600_000_000, 1L << 30, MachineFitVerdict.Fits, usable, null, false, false, false);
    }
}
