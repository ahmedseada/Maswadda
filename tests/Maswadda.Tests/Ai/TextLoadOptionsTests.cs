using Idrak.Abstraction;
using Idrak.Models;
using Maswadda.Ai.Idrak;
using Xunit;
using Xunit.Abstractions;

namespace Maswadda.Tests.Ai;

/// <summary>How decoders are loaded: the weights' format, element type and placement left to Idrak (AutoWeights, its
/// defaults), and the long first load of Large GGUF models stated in the can-run message.</summary>
public sealed class TextLoadOptionsTests(ITestOutputHelper output)
{
    [Fact]
    public void TextOptions_LeaveTheWeightsFormatAndPlacementToIdrak()
    {
        PretrainedOptions options = IdrakModelHost.TextOptions(Device.Cpu, 2048);

        Assert.True(options.AutoWeights);
        Assert.Equal(2048, options.AutoWeightsContext);
        Assert.Equal(2048, options.MaxPositions);
        Assert.False(options.Int8 || options.Int4 || options.BFloat16);
        Assert.Null(options.PackedFormatName);
        Assert.Null(options.WeightPlacement);
        Assert.Null(options.KeepPacked);
    }

    [Fact]
    public void LargeGgufModels_SayTheFirstLoadTakesMinutes()
    {
        var coder7B = new DiscoveredIdrakModel("qwen2.5-coder-7b-instruct-q4_k_m.gguf", @"C:\m\coder7b.gguf", IdrakModelRole.Coding, "qwen2", true)
        {
            Parameters = 7_615_616_512,
            DiskBytes = 4_683_073_952
        };
        var coder05B = coder7B with { Name = "qwen2.5-coder-0.5b.gguf", Parameters = 494_032_768, DiskBytes = 400_000_000 };
        var safetensors7B = coder7B with { IsGguf = false };

        Assert.Contains("1–2 minutes", AiReadinessEvaluator.LoadTimeNote(coder7B, onGpu: true), StringComparison.Ordinal);
        Assert.Contains("a minute or more", AiReadinessEvaluator.LoadTimeNote(coder7B, onGpu: false), StringComparison.Ordinal);
        Assert.Equal(string.Empty, AiReadinessEvaluator.LoadTimeNote(coder05B, onGpu: true));
        Assert.Equal(string.Empty, AiReadinessEvaluator.LoadTimeNote(safetensors7B, onGpu: true));
    }

    /// <summary>
    /// Real load, opt-in: set MASWADDA_GPU_GGUF to a GGUF decoder (e.g. qwen2.5-coder-7b-instruct-q4_k_m.gguf). Loads it on
    /// the first GPU with the app's options, checks the layers are placed on the device, and reports tokens per second.
    /// </summary>
    [Fact]
    public async Task RealGguf_OnTheGpu_PutsItsLayersOnTheDevice_WhenConfigured()
    {
        string? path = Environment.GetEnvironmentVariable("MASWADDA_GPU_GGUF");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return;
        }

        IdrakPluginBootstrapper.EnsureRegistered();
        Device? gpu = Device.Available.FirstOrDefault(d => d.IsGpu);
        if (gpu is null)
        {
            output.WriteLine("No GPU device: skipped.");
            return;
        }

        var clock = System.Diagnostics.Stopwatch.StartNew();
        using PretrainedModel model = PretrainedModel.Load(path, IdrakModelHost.TextOptions(gpu, 2048));
        TimeSpan load = clock.Elapsed;
        output.WriteLine($"load {load.TotalSeconds:0.0} s on {gpu}; placement: {model.Placement}; weights: {model.Weights}");
        Assert.NotNull(model.Placement);
        Assert.True(model.Placement!.DeviceLayers > 0, $"no layer on {gpu}: {model.Placement}");

        (string text, Idrak.Abstraction.Generation.GenerationStats? stats, _) = await IdrakChat.GenerateAsync(
            model, "You are a helpful coding assistant.", "Write a C# method that reverses a string.", 96, 0f, 2048, CancellationToken.None);
        output.WriteLine($"{stats?.GeneratedTokens} tokens at {stats?.TokensPerSecond:0.0} tok/s");
        output.WriteLine(text);
        Assert.False(string.IsNullOrWhiteSpace(text));
    }
}
