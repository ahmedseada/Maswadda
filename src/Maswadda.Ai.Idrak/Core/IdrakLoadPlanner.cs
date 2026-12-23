using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Idrak.Abstraction;
using Idrak.Abstraction.Formats;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Models.Abstractions;
using Maswadda.Application.Ports;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// What Idrak decides for a decoder before any weight is read, as <see cref="PretrainedModel.Load"/> decides it: the weights'
/// format (<see cref="AutoWeights.Choose"/>) and, on a GPU, where the layers go (<see cref="WeightPlacements"/>), from the
/// model's <see cref="DecoderSpec"/> and the memory the device reports free.
/// </summary>
/// <param name="Verdict">Fits (the chosen format fits the device), Tight (Idrak splits or streams it), DoesNotFit (Idrak refuses the load), Unknown (no decoder spec).</param>
/// <param name="Weights">Idrak's weights choice (for DoesNotFit: the smallest format's figures), or null when unknown.</param>
/// <param name="Placement">Idrak's placement of the layers when they do not all fit the device, or null.</param>
/// <param name="Summary">Idrak's own wording of the choice, the placement or the refusal.</param>
public sealed record IdrakLoadPlan(MachineFitVerdict Verdict, WeightsChoice? Weights, WeightPlan? Placement, string Summary)
{
    /// <summary>The weights and working memory Idrak counted (0 when unknown).</summary>
    public long NeededBytes => Weights?.NeededBytes ?? 0;

    /// <summary>The memory the device reported free when planned, or null.</summary>
    public long? AvailableBytes => Weights?.AvailableBytes;

    public static IdrakLoadPlan Unknown(string why) => new(MachineFitVerdict.Unknown, null, null, why);
}

/// <summary>
/// Asks Idrak how it will load a decoder (Maswadda translates, never estimates). Idrak has no public dry run of
/// <see cref="PretrainedModel.Load"/>, so this calls the same public steps Load calls, with the same inputs. Models other
/// than decoders have no memory plan in Idrak: their verdict is Unknown.
/// </summary>
public static class IdrakLoadPlanner
{
    private static readonly ConcurrentDictionary<string, (DateTime Written, DecoderSpec? Spec)> Specs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The decoder spec of a model folder or .gguf file, as Idrak reads it (null when it cannot).</summary>
    public static DecoderSpec? SpecOf(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            string full = Path.GetFullPath(path);
            DateTime written = File.Exists(full) ? File.GetLastWriteTimeUtc(full) : File.GetLastWriteTimeUtc(Path.Combine(full, "config.json"));
            if (Specs.TryGetValue(full, out var cached) && cached.Written == written)
            {
                return cached.Spec;
            }

            IdrakPluginBootstrapper.EnsureRegistered();
            string folder = CheckpointFormats.For(full).Prepare(full);       // a .gguf file: Idrak's config from its metadata
            DecoderSpec? spec = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "config.json"))) is JsonObject config
                && ((string?)config["architectures"]?[0] ?? (string?)config["architecture"]) is { Length: > 0 } architecture
                && PretrainedArchitectures.Names.Contains(architecture)
                    ? PretrainedArchitectures.Get(architecture).Spec(config, [])
                    : null;
            Specs[full] = (written, spec);
            return spec;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    /// <summary>Idrak's plan for <paramref name="model"/> on <paramref name="device"/> with room for <paramref name="context"/> tokens.</summary>
    public static IdrakLoadPlan Plan(DiscoveredIdrakModel model, Device device, int context)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(device);
        if (model.Role is not (IdrakModelRole.Chat or IdrakModelRole.Coding) || string.IsNullOrWhiteSpace(model.Path))
        {
            return IdrakLoadPlan.Unknown("Idrak plans memory for language models only.");
        }

        return SpecOf(model.Path) is { } spec
            ? Plan(spec, device, context, model.Name)
            : IdrakLoadPlan.Unknown("Idrak could not read the model's spec.");
    }

    /// <summary>Idrak's plan for <paramref name="spec"/> on <paramref name="device"/> (the steps of <see cref="PretrainedModel.Load"/>).</summary>
    public static IdrakLoadPlan Plan(DecoderSpec spec, Device device, int context, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(device);
        int tokens = Math.Min(Math.Max(1, context), spec.MaxPositions);
        long? free = device.Backend.AvailableMemory();
        bool mayLeaveDevice = device.IsGpu
            && !WeightPlacements.DefaultName.Equals(WeightPlacements.AllOnDevice, StringComparison.OrdinalIgnoreCase);
        bool offload = ComputeResources.OffloadToHostMemory || mayLeaveDevice;
        string model = $"{name ?? "The model"} on {device}";

        // With offload on, Choose returns the smallest format marked Offload when nothing fits (Idrak's figures either way).
        WeightsChoice weights = AutoWeights.Choose(spec, tokens, free, offload: true, model: model);
        if (weights.Fits)
        {
            return new IdrakLoadPlan(MachineFitVerdict.Fits, weights, null, weights.ToString());
        }

        if (!offload)
        {
            try
            {
                AutoWeights.Choose(spec, tokens, free, offload: false, model: model);
            }
            catch (InsufficientMemoryException refused)
            {
                return new IdrakLoadPlan(MachineFitVerdict.DoesNotFit, weights with { Offload = false }, null, refused.Message);
            }
        }

        WeightPlan? placement = mayLeaveDevice
            ? WeightPlacements.Get(WeightPlacements.DefaultName).Place(
                AutoWeights.PlacementRequest(spec, weights.Format, tokens, device, free, WeightPlacements.DefaultDeviceLayers))
            : null;
        return new IdrakLoadPlan(MachineFitVerdict.Tight, weights, placement, placement?.ToString() ?? weights.ToString());
    }
}
