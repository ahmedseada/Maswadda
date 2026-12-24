using System.Text;
using System.Text.Json.Nodes;
using Maswadda.Ai.Idrak;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Maswadda.Tests.Ai;

/// <summary>
/// Selecting a card counts its tokens on the UI thread. That once searched the disk for models: opening each GGUF file
/// takes over a second, so clicks and drags waited for seconds. These tests count file reads instead of timing them.
/// </summary>
[Trait("Category", "Ai")]
public sealed class ModelScanResponsivenessTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"MaswaddaScan_{Guid.NewGuid():N}");
    private readonly GgufCatalog _catalog = new();

    public ModelScanResponsivenessTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        _catalog.Gate.Set();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // A temporary folder still in use is left to the system.
        }
    }

    [Fact]
    public void AnUnchangedGgufFile_IsOpenedOnce_AndAgainOnlyWhenItChanges()
    {
        _catalog.Gate.Set();
        string file = WriteGguf("model.gguf");
        using IdrakModelLocator locator = Locator();

        for (int i = 0; i < 3; i++)
        {
            locator.Invalidate();
            Assert.Equal("Qwen3ForCausalLM", Assert.Single(locator.DiscoverInstalledModels(), m => m.IsGguf).Architecture);
        }

        Assert.Equal(1, _catalog.GgufReads);

        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(-5));
        locator.Invalidate();
        locator.DiscoverInstalledModels();
        Assert.Equal(2, _catalog.GgufReads);
    }

    [Fact]
    public async Task CountingTokens_DoesNotWaitForTheModelScan_AndSaysWhenItIsDone()
    {
        WriteGguf("model.gguf");
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<ISettingsService>(new FakeSettingsService(AppSettings.Default));
        services.AddSingleton(Locator());
        services.AddMaswaddaIdrakAi();
        await using ServiceProvider provider = services.BuildServiceProvider();
        ITokenCounterPort counter = provider.GetRequiredService<ITokenCounterPort>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        counter.EstimatesChanged += ready.SetResult;

        // The scan is held at the GGUF file: the count must come back anyway.
        TokenBudgetEstimate first = await Task.Run(() => counter.EstimateTokens(["some words on a card"])).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.True(first.TokenCount > 0);
        Assert.Null(first.ModelName);
        Assert.False(ready.Task.IsCompleted);

        _catalog.Gate.Set();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal("model", counter.EstimateTokens(["some words on a card"]).ModelName);
    }

    private IdrakModelLocator Locator()
    {
        var options = new IdrakAiOptions { SearchIdrakCaches = false };
        options.ExtraRoots.Add(_root);
        return new IdrakModelLocator(new FakeSettingsService(AppSettings.Default), NullLogger<IdrakModelLocator>.Instance, options, _catalog);
    }

    /// <summary>The smallest valid GGUF file: version 3, one metadata entry (the architecture), one tensor listed with 600 million values.</summary>
    private string WriteGguf(string name)
    {
        string path = Path.Combine(_root, name);
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("GGUF"u8);
        writer.Write(3u);
        writer.Write(1UL); // tensors
        writer.Write(1UL); // metadata entries
        Text("general.architecture");
        writer.Write(8u); // a string value
        Text("qwen3");
        Text("token_embd.weight");
        writer.Write(1u); // dimensions
        writer.Write(600_000_000UL);
        writer.Write(0u); // float32
        writer.Write(0UL); // offset
        writer.Write(new byte[64]);
        return path;

        void Text(string value)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            writer.Write((ulong)bytes.Length);
            writer.Write(bytes);
        }
    }

    private sealed class GgufCatalog : IModelArchitectureCatalog
    {
        private readonly FakeArchitectureCatalog _inner = new();
        private int _ggufReads;

        public ManualResetEventSlim Gate { get; } = new();
        public int GgufReads => _ggufReads;

        public string? GgufArchitecture(string ggufArchitecture)
        {
            Interlocked.Increment(ref _ggufReads);
            Gate.Wait(TimeSpan.FromSeconds(60));
            return "Qwen3ForCausalLM";
        }

        public bool IsDecoder(string architecture) => _inner.IsDecoder(architecture);
        public bool IsEncoder(string architecture) => _inner.IsEncoder(architecture);
        public bool IsSeq2Seq(string architecture) => _inner.IsSeq2Seq(architecture);
        public bool IsSpeechRecognizer(string architecture) => _inner.IsSpeechRecognizer(architecture);
        public bool IsSpeechSynthesizer(string architecture) => _inner.IsSpeechSynthesizer(architecture);
        public bool IsImageModel(string architecture) => _inner.IsImageModel(architecture);
        public bool IsVisionLanguage(string architecture, JsonObject config) => _inner.IsVisionLanguage(architecture, config);
        public long? DecoderParameters(string architecture, JsonObject config) => _inner.DecoderParameters(architecture, config);
    }
}
