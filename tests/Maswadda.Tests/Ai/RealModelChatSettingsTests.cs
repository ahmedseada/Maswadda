using System.Diagnostics;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services;
using Maswadda.Infrastructure;
using Maswadda.Infrastructure.Configuration;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Ai;

/// <summary>
/// Opt-in (MASWADDA_REAL_MODELS_DIR), M11 with real models through the app's own services: what Idrak foretells of a format, what
/// its load does, and how the chat with the pad answers ten questions. One format a run: MASWADDA_CHAT_MODEL (part of the path)
/// and MASWADDA_CHAT_WEIGHTS (empty: as stored), or MASWADDA_CHAT_COPY with a new folder to save a copy there and use it.
/// </summary>
[Trait("Category", "RealModels")]
public sealed class RealModelChatSettingsTests(ITestOutputHelper output) : IDisposable
{
    // Written before the first run, and not changed since.
    private static readonly (string Question, string[] Right)[] Questions =
    [
        ("What is the capital of France? Answer with one word.", ["Paris"]),
        ("What is 17 + 25? Answer with the number only.", ["42"]),
        ("What is the chemical symbol for gold? Answer with the symbol only.", ["Au"]),
        ("How many days are in a leap year? Answer with the number only.", ["366"]),
        ("Which planet is known as the Red Planet? Answer with one word.", ["Mars"]),
        ("Who wrote the play Romeo and Juliet? Answer with the name only.", ["Shakespeare"]),
        ("ما هي عاصمة مصر؟ أجب بكلمة واحدة.", ["القاهرة"]),
        ("كم عدد أيام الأسبوع؟ أجب بالرقم فقط.", ["7", "٧", "سبعة"]),
        ("ما هو أكبر كوكب في المجموعة الشمسية؟ أجب بكلمة واحدة.", ["المشتري"]),
        ("ما ناتج 8 × 7؟ أجب بالرقم فقط.", ["56", "٥٦"])
    ];

    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaRealSettings_{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task RealModel_LoadsAsForetold_AndAnswers()
    {
        if (Environment.GetEnvironmentVariable("MASWADDA_REAL_MODELS_DIR") is not { Length: > 0 } models
            || Environment.GetEnvironmentVariable("MASWADDA_CHAT_MODEL") is not { Length: > 0 } name)
        {
            return;
        }

        string? weights = Environment.GetEnvironmentVariable("MASWADDA_CHAT_WEIGHTS") is { Length: > 0 } w ? w : null;
        var services = new ServiceCollection();
        services.AddMaswaddaInfrastructure(new MaswaddaStorageOptions { DataDirectory = Path.Combine(_root, "Data") });
        services.AddSingleton<IOperationTracker, OperationTracker>();
        services.AddMaswaddaIdrakAi(o => o.SearchIdrakCaches = false);
        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.InitializeMaswaddaStorageAsync();
        ISettingsService settings = sp.GetRequiredService<ISettingsService>();
        await settings.SaveAsync(AppSettings.Default with { EnableAiFeatures = true, IdrakModelsDirectory = models });
        string path = sp.GetRequiredService<IdrakModelLocator>().DiscoverInstalledModels().First(m => m.Path.Contains(name, StringComparison.OrdinalIgnoreCase)).Path;
        IChatModelSettingsPort port = sp.GetRequiredService<IChatModelSettingsPort>();
        ChatModelFit fit = await FitAsync(path);
        foreach (WeightFormat f in fit.Formats)
        {
            output.WriteLine($"  {f.Name}: {AiGuidance.FormatBytes(f.Bytes)}, {f.Fit}{(f.GainsNothing ? ", gains nothing" : "")}. {f.Detail}");
        }

        if (Environment.GetEnvironmentVariable("MASWADDA_CHAT_COPY") is { Length: > 0 } folder)
        {
            WeightFormat wanted = fit.Formats.First(f => f.Weights == weights);
            var writing = Stopwatch.StartNew();
            AiResult<string> saved = await port.SaveCopyAsync(new(path, weights!, $"m11-{weights}", folder, wanted.Bytes));
            Assert.True(saved.IsSuccess, saved.Message);
            output.WriteLine($"copy: {writing.Elapsed.TotalSeconds:0} s, {AiGuidance.FormatBytes(new FileInfo(saved.Value!).Length)}; foretold {AiGuidance.FormatBytes(wanted.Bytes)}");
            Assert.Contains(sp.GetRequiredService<IdrakModelLocator>().DiscoverInstalledModels(), m => ModelSlotBindings.SamePath(m.Path, saved.Value!));
            (path, weights) = (saved.Value!, null);
            fit = await FitAsync(path);
        }

        WeightFormat foretold = fit.Formats.First(f => f.Weights == weights);
        var loading = Stopwatch.StartNew();
        var parts = new List<double>();
        AiResult<string> used = await port.UseAsync(new(path, false), path, new(weights), new Progress<double>(parts.Add));
        output.WriteLine($"{Path.GetFileName(path)}, {foretold.Name}: foretold {AiGuidance.FormatBytes(foretold.Bytes)}, {foretold.Fit} ({foretold.Detail}); load {loading.Elapsed.TotalSeconds:0.0} s, {parts.Count} reports: {used.Value ?? used.Message}");
        Assert.True(used.IsSuccess, used.Message);
        WeightFormat loaded = (await FitAsync(path)).Formats.Single(f => f.IsLoaded);
        output.WriteLine($"loaded: {loaded.Fit}. {loaded.Detail}");
        output.WriteLine($"memory: {GpuUsed()} MiB on the GPU, {AiGuidance.FormatBytes(Process.GetCurrentProcess().WorkingSet64)} working set, {AiGuidance.FormatBytes(Process.GetCurrentProcess().PrivateMemorySize64)} private");

        IPadChatPort chat = sp.GetRequiredService<IPadChatPort>();
        int right = 0;
        foreach ((string question, string[] expected) in Questions)
        {
            var asking = Stopwatch.StartNew();
            AiResult<PadChatReply> reply = await chat.ReplyAsync(new PadChatRequest([], [], question, false, path));
            string answer = reply.Value?.Answer ?? reply.Message ?? string.Empty;
            bool isRight = reply.IsSuccess && expected.Any(e => answer.Contains(e, StringComparison.OrdinalIgnoreCase));
            right += isRight ? 1 : 0;
            output.WriteLine($"{(isRight ? "right" : "WRONG")} {asking.Elapsed.TotalSeconds:0.0} s: {question} -> {answer.ReplaceLineEndings(" ")}");
        }

        using ModelLease<PretrainedModel> lease = await sp.GetRequiredService<IdrakModelHost>().LeaseTextAsync(path, chosen: new(weights));
        (_, GenerationStats? stats, _) = await IdrakChat.GenerateAsync(lease.Model, "You are a helpful assistant.", "Tell a story about a lighthouse keeper.", 128, 0f, 2048, CancellationToken.None);
        output.WriteLine($"RESULT {Path.GetFileName(path)} {foretold.Name}: {right} of {Questions.Length} right, {stats?.TokensPerSecond:0.0} tokens/s over {stats?.GeneratedTokens}, {GpuUsed()} MiB on the GPU after");
        output.WriteLine($"notes: {string.Join("; ", lease.Model.Notes)}");
        await settings.SaveAsync(ChatModelChoices.With(settings.Current, path, new()));

        async Task<ChatModelFit> FitAsync(string model)
        {
            AiResult<ChatModelFit> read = await port.ReadAsync(new(model, false), null, null);
            Assert.True(read.IsSuccess, read.Message);
            output.WriteLine($"{read.Value!.ModelName} on {read.Value.Device}, {AiGuidance.FormatBytes(read.Value.FreeBytes ?? 0)} free, kept conversions: {read.Value.Kept.Files}");
            return read.Value;
        }
    }

    private static string GpuUsed()
    {
        using Process? smi = Process.Start(new ProcessStartInfo("nvidia-smi", "--query-gpu=memory.used --format=csv,noheader,nounits") { RedirectStandardOutput = true, CreateNoWindow = true });
        return smi?.StandardOutput.ReadToEnd().Trim() ?? "?";
    }
}
