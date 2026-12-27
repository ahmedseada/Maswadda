using Maswadda.Ai.Idrak;
using Maswadda.Ai.Idrak.Proposals;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Maswadda.Tests.Proposals;

/// <summary>
/// The app's AI services in a temp folder, for the proposal adapters: with a model that only looks installed (its answers
/// come from a <see cref="ScriptedChat"/>), without one, or with a real one.
/// </summary>
internal sealed class ProposalAi : IAsyncDisposable
{
    /// <summary>The folder of real models, or null: then the real-model tests do nothing.</summary>
    public static string? RealModels => Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is { Length: > 0 } folder ? folder : null;

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaProposals_{Guid.NewGuid():N}");
    private readonly ServiceProvider _services;

    private ProposalAi()
    {
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        _services = services.BuildServiceProvider();
    }

    public IdrakAiContext Context => _services.GetRequiredService<IdrakAiContext>();

    public T Get<T>() where T : notnull => _services.GetRequiredService<T>();

    public static async Task<ProposalAi> CreateAsync(bool withModel = true)
    {
        var ai = new ProposalAi();
        string models = Path.Combine(ai._root, "Models");
        Directory.CreateDirectory(models);
        if (withModel)
        {
            string folder = Path.Combine(models, "Qwen3-0.6B");
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "config.json"), """{"architectures":["Qwen3ForCausalLM"]}""");
            await File.WriteAllBytesAsync(Path.Combine(folder, "model.safetensors"), new byte[64]);
        }

        await ai.UseModelsAsync(models);
        return ai;
    }

    /// <summary>The services with the installed model named <paramref name="model"/> chosen for <paramref name="slot"/>, or null when it is not here.</summary>
    public static async Task<ProposalAi?> CreateRealAsync(string model, AiModelSlot slot = AiModelSlot.Chat)
    {
        if (RealModels is not { } folder)
        {
            return null;
        }

        var ai = new ProposalAi();
        await ai.UseModelsAsync(folder);
        DiscoveredIdrakModel? found = ai.Get<IdrakModelLocator>().Resolve(slot).Candidates
            .FirstOrDefault(m => m.Path.Contains(model, StringComparison.OrdinalIgnoreCase));
        if (found is null)
        {
            await ai.DisposeAsync();
            return null;
        }

        ISettingsService settings = ai.Get<ISettingsService>();
        await settings.SaveAsync(ModelSlotBindings.With(settings.Current, slot.ToString(), found.Path));
        return ai;
    }

    private async Task UseModelsAsync(string folder)
    {
        await _services.InitializeMaswaddaStorageAsync();
        await Get<ISettingsService>().SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = folder });
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }
}

/// <summary>Answers questions from a list, or passes them to a real model, and keeps both. A word counts as one token.</summary>
internal sealed class ScriptedChat(IEnumerable<string> answers, int room = 1000, Action? onAsk = null, ProposalChat? real = null) : ProposalChat
{
    private readonly Queue<string> _answers = new(answers);

    public List<string> Questions { get; } = [];

    public List<string> Systems { get; } = [];

    public List<string> Replies { get; } = [];

    public override async Task<string> AskAsync(string system, string user, int maxTokens, IProgress<string>? preview = null)
    {
        Questions.Add(user);
        Systems.Add(system);
        onAsk?.Invoke();
        string reply = real is not null ? await real.AskAsync(system, user, maxTokens, preview) : _answers.Dequeue();
        if (real is null)
        {
            for (int end = 1; end <= reply.Length; end++)
            {
                preview?.Report(reply[..end]);
            }
        }

        Replies.Add(reply);
        return reply;
    }

    public override int RoomFor(string system, int maxTokens) => real?.RoomFor(system, maxTokens) ?? room;

    public override int CountTokens(string text) => real?.CountTokens(text) ?? text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    protected override void Dispose(bool disposing) => real?.Dispose();
}
