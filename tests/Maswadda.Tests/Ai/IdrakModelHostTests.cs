using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Models.Abstractions;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Maswadda.Tests.Ai;

/// <summary>Maswadda's settings, device fallback and notices over Idrak's model host, with fake models (nothing is read from disk).</summary>
[Trait("Category", "Ai")]
public sealed class IdrakModelHostTests : IAsyncLifetime
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaModelHost_{Guid.NewGuid():N}");
    private ServiceProvider _services = null!;
    private IdrakModelHost _host = null!;
    private ISettingsService _settings = null!;

    public async Task InitializeAsync()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        _services = services.BuildServiceProvider();
        await _services.InitializeMaswaddaStorageAsync();
        _settings = _services.GetRequiredService<ISettingsService>();
        await _settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true });
        _host = _services.GetRequiredService<IdrakModelHost>();
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void ModelsLendEachOtherGpuMemory_UnlessTheVariableSaysOtherwise()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("IDRAK_LEND_DEVICE_MEMORY")))
        {
            Assert.True(ComputeResources.LendDeviceMemory);
        }
    }

    [Fact]
    public async Task Unload_LeavesAModelInUse_AndUnloadsItAfterItsLease()
    {
        var unloaded = new List<string>();
        _host.ModelUnloaded += unloaded.Add;
        ModelLease<FakeModel> lease = await LeaseAsync("a", _ => new FakeModel());

        Assert.Equal(0, await _host.UnloadIdleModelsAsync());
        await _host.UnloadAllModelsAsync();
        await _settings.SaveAsync(_settings.Current with { HeavyModelIdleMinutes = _settings.Current.HeavyModelIdleMinutes + 1 });
        Assert.False(lease.Model.Disposed);
        LoadedModelLeaseInfo inUse = Assert.Single(_host.GetLoadedModels());
        Assert.Equal(("a", "Test", (DateTimeOffset?)null), (inUse.Name, inUse.Role, inUse.ExpiresAt));

        lease.Dispose();
        lease.Dispose();
        Assert.NotNull(Assert.Single(_host.GetLoadedModels()).ExpiresAt);       // the idle time of the settings
        Assert.Equal(1, await _host.UnloadIdleModelsAsync());
        Assert.True(lease.Model.Disposed);
        Assert.Equal(0, _host.LoadedCount);
        Assert.Equal(PathOf("a"), Assert.Single(unloaded));                     // announced before the unload returns
    }

    [Fact]
    public async Task AFailedLoad_FailsItsCallers_LeavesNothingLoaded_AndTheNextLoadWorks()
    {
        await Assert.ThrowsAsync<InvalidDataException>(() => LeaseAsync("a", _ => throw new InvalidDataException("broken")));
        Assert.Empty(_host.GetLoadedModels());

        using ModelLease<FakeModel> lease = await LeaseAsync("a", _ => new FakeModel());
        Assert.False(lease.Model.Disposed);
    }

    [Fact]
    public async Task ConcurrentLoadsOfOneModel_LoadItOnce_AndShareIt()
    {
        int loads = 0;
        using var release = new ManualResetEventSlim();
        FakeModel Load(Device _)
        {
            Interlocked.Increment(ref loads);
            Assert.True(release.Wait(Limit));
            return new FakeModel();
        }

        Task<ModelLease<FakeModel>>[] callers = [.. Enumerable.Range(0, 4).Select(_ => LeaseAsync("a", Load))];
        release.Set();
        ModelLease<FakeModel>[] leases = await Task.WhenAll(callers).WaitAsync(Limit);

        Assert.Equal(1, loads);
        Assert.All(leases, l => Assert.Same(leases[0].Model, l.Model));
        foreach (ModelLease<FakeModel> lease in leases.Skip(1))
        {
            lease.Dispose();
        }

        Assert.Equal(0, await _host.UnloadIdleModelsAsync());                   // the first still holds it
        leases[0].Dispose();
        Assert.Equal(1, await _host.UnloadIdleModelsAsync());
    }

    [Fact]
    public async Task ACancelledLoad_LeavesAtOnce_AndItsModelCanBeUnloaded()
    {
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _host.LoadedModelsChanged += () => loaded.TrySetResult();
        Task<ModelLease<FakeModel>> caller = LeaseAsync("a", _ =>
        {
            started.Set();
            Assert.True(release.Wait(Limit));
            return new FakeModel();
        }, stop.Token);
        Assert.True(started.Wait(Limit));

        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => caller.WaitAsync(Limit));
        release.Set();
        await loaded.Task.WaitAsync(Limit);

        // Its lease ends by itself, so the model is idle soon after the load.
        for (int i = 0; i < 100 && _host.GetLoadedModels().Any(m => m.ExpiresAt is null); i++)
        {
            await Task.Delay(50);
        }

        Assert.Equal(1, await _host.UnloadIdleModelsAsync());
    }

    [Fact]
    public async Task KeepAlive_FollowsTheSettings()
    {
        await _settings.SaveAsync(_settings.Current with { HeavyModelIdleMinutes = -1 });
        ModelLease<FakeModel> lease = await LeaseAsync("a", _ => new FakeModel());
        lease.Dispose();
        LoadedModelLeaseInfo warm = Assert.Single(_host.GetLoadedModels());
        Assert.True(warm.IsPinnedWarm);
        Assert.Null(warm.ExpiresAt);
        Assert.Equal(0, await _host.UnloadIdleModelsAsync());                   // kept warm: only "unload all" frees it

        await _settings.SaveAsync(_settings.Current with { HeavyModelIdleMinutes = 5 });
        Assert.True(lease.Model.Disposed);

        // A setting changed while the model is in use counts when its use ends.
        lease = await LeaseAsync("a", _ => new FakeModel());
        await _settings.SaveAsync(_settings.Current with { HeavyModelIdleMinutes = 0 });
        Assert.False(lease.Model.Disposed);
        lease.Dispose();
        Assert.True(lease.Model.Disposed);

        lease = await LeaseAsync("a", _ => new FakeModel());
        lease.Dispose();
        await _settings.SaveAsync(_settings.Current with { HeavyModelIdleMinutes = -1 });
        (await LeaseAsync("a", _ => new FakeModel())).Dispose();
        Assert.Null(Assert.Single(_host.GetLoadedModels()).ExpiresAt);
        await _settings.SaveAsync(_settings.Current with { EnableAiFeatures = false });
        Assert.Empty(_host.GetLoadedModels());
    }

    [Fact]
    public async Task ChoosingAnotherModel_UnloadsTheTextModelNoSlotUsesAnyMore()
    {
        await _settings.SaveAsync(ModelSlotBindings.With(_settings.Current, ModelSlotBindings.Chat, PathOf("small")));
        ModelLease<FakeModel> small = await LeaseAsync("small", _ => new FakeModel(), role: "Text");
        ModelLease<FakeModel> encoder = await LeaseAsync("encoder", _ => new FakeModel());
        encoder.Dispose();

        await _settings.SaveAsync(ModelSlotBindings.With(_settings.Current, ModelSlotBindings.Coder, PathOf("coder")));
        await _settings.SaveAsync(ModelSlotBindings.With(_settings.Current, ModelSlotBindings.Chat, PathOf("big")));
        Assert.False(small.Model.Disposed);                                     // it was answering
        small.Dispose();

        await _settings.SaveAsync(ModelSlotBindings.With(_settings.Current, ModelSlotBindings.Chat, PathOf("small")));
        Assert.False(small.Model.Disposed);                                     // chosen again
        await _settings.SaveAsync(ModelSlotBindings.With(_settings.Current, ModelSlotBindings.Chat, PathOf("big")));
        Assert.True(small.Model.Disposed);
        Assert.Equal("encoder", Assert.Single(_host.GetLoadedModels()).Name);   // the slots' choice is about text models
    }

    [Fact]
    public async Task SwitchingTheModelOfAChat_UnloadsTheOtherIdleTextModels()
    {
        ModelLease<FakeModel> small = await LeaseAsync("small", _ => new FakeModel(), role: "Text");
        ModelLease<FakeModel> big = await LeaseAsync("big", _ => new FakeModel(), role: "Text");
        ModelLease<FakeModel> busy = await LeaseAsync("busy", _ => new FakeModel(), role: "Text");
        ModelLease<FakeModel> encoder = await LeaseAsync("encoder", _ => new FakeModel());
        small.Dispose();
        big.Dispose();
        encoder.Dispose();

        await _host.UnloadOtherTextModelsAsync(PathOf("big"));
        Assert.Equal((true, false, false, false), (small.Model.Disposed, big.Model.Disposed, busy.Model.Disposed, encoder.Model.Disposed));

        await _host.UnloadOtherTextModelsAsync(null);
        Assert.Equal((true, false, false), (big.Model.Disposed, busy.Model.Disposed, encoder.Model.Disposed));
        busy.Dispose();
    }

    [Fact]
    public async Task AModelThatFailsToLoad_IsNotTriedOnAnotherDevice()
    {
        var tried = new List<Device>();
        FakeModel Load(Device device)
        {
            tried.Add(device);
            throw new InvalidOperationException("no kernels");
        }

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => LeaseAsync("a", Load));

        Assert.Equal("no kernels", error.Message);
        Assert.Equal([Device.Default], tried);
        Assert.Null(_services.GetRequiredService<IdrakDeviceResolver>().ChooseFor(AiModelSlot.Chat).Notice);
    }

    [Fact]
    public async Task AListenerThatAsksForTheModels_IsToldOfTheNewList()
    {
        var counts = new List<int>();
        _host.LoadedModelsChanged += () => counts.Add(_host.GetLoadedModels().Count);
        (await LeaseAsync("a", _ => new FakeModel())).Dispose();
        await _host.UnloadAllModelsAsync();

        Assert.Equal(0, counts[^1]);
        Assert.Equal(2, counts.Count);
    }

    [Fact]
    public async Task ARealDecoder_LoadsThroughTheHost_AndABrokenFolderFails()
    {
        string folder = Path.Combine(_root, "tiny");
        var spec = new DecoderSpec
        {
            Vocabulary = 300, Dim = 32, Layers = 2, Heads = 4, KvHeads = 2, HeadDim = 8, FfDim = 64, MaxPositions = 128,
            Rope = new RopeSettings(10000f), NormEpsilon = 1e-6f, QkNorm = true
        };
        Directory.CreateDirectory(_root);
        PretrainedModel.Create(folder, spec, "Qwen3ForCausalLM", new ModelFiles { Tokenizer = Tokenizer() }, new CreateOptions { Families = IdrakFamilies.Text, ChatTemplateReader = Idrak.Text.JinjaChatTemplate.Reader, Device = Device.Cpu, Seed = 1 }).Dispose();
        await _settings.SaveAsync(_settings.Current with { AiDevice = "cpu" });

        using (ModelLease<PretrainedModel> lease = await _host.LeaseTextAsync(folder))
        {
            Assert.Equal(2, lease.Model.Spec.Layers);
            Assert.Equal("Text", Assert.Single(_host.GetLoadedModels()).Role);
        }

        Assert.Equal(1, await _host.UnloadIdleModelsAsync());
        await Assert.ThrowsAnyAsync<Exception>(() => _host.LeaseTextAsync(Path.Combine(_root, "missing")));
        Assert.Empty(_host.GetLoadedModels());
    }

    private IPretrainedTokenizer Tokenizer()
    {
        string text = Path.Combine(_root, "text.txt");
        File.WriteAllText(text, "a tiny text to train a tiny tokenizer");
        return TokenizerTrainers.Of(TokenizerTrainers.Bpe).Train([text], new TokenizerTrainingOptions { VocabularySize = 300, MinFrequency = 1, SpecialTokens = ["<|im_start|>", "<|im_end|>"], Workers = 1 });
    }

    private string PathOf(string name) => Path.Combine(_root, name);

    private Task<ModelLease<FakeModel>> LeaseAsync(string name, Func<Device, FakeModel> load, CancellationToken ct = default, string role = "Test") =>
        _host.LeaseAsync(PathOf(name), AiModelSlot.Chat, role, (_, device) => load(device), ct);

    private sealed class FakeModel : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;
    }
}
