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
/// What Idrak decides for a decoder before any weight is read, as <see cref="PretrainedModel.Load"/> decides it: the memory
/// its stored weights and a run take (<see cref="AutoWeights.PlacementRequest"/>) and, on a GPU, where the layers go
/// (<see cref="WeightPlacements"/>).
/// </summary>
/// <param name="Verdict">Fits (every layer fits the device), Tight (Idrak splits or streams it), Unknown (no decoder spec).</param>
/// <param name="Request">What Idrak counted from the checkpoint, or null when unknown.</param>
/// <param name="Placement">Idrak's placement of the layers when they do not all fit the device, or null.</param>
/// <param name="Context">The tokens the memory was counted for.</param>
/// <param name="Summary">Idrak's own wording of the placement, or its figures.</param>
public sealed record IdrakLoadPlan(MachineFitVerdict Verdict, WeightPlacementRequest? Request, WeightPlan? Placement, int Context, string Summary)
{
    /// <summary>The memory of a run beside the weights that Idrak counted (0 when unknown).</summary>
    public long WorkingBytes => Request is { } r ? r.WorkingBytes + (r.Layers * r.LayerCacheBytes) : 0;

    /// <summary>The weights and working memory Idrak counted (0 when unknown).</summary>
    public long NeededBytes => WeightBytes + WorkingBytes;

    /// <summary>The weights alone (0 when unknown).</summary>
    public long WeightBytes => Request is { } r ? r.FixedBytes + (r.Layers * r.LayerBytes) : 0;

    /// <summary>The memory the device reported free when planned, or null.</summary>
    public long? AvailableBytes => Request?.AvailableBytes;

    public static IdrakLoadPlan Unknown(string why) => new(MachineFitVerdict.Unknown, null, null, 0, why);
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

            string folder = PretrainedModel.FormatOf(full, IdrakFamilies.Text).Prepare(full);       // a .gguf file: Idrak's config from its metadata
            DecoderSpec? spec = JsonNode.Parse(File.ReadAllText(Path.Combine(folder, "config.json"))) is JsonObject config
                && ((string?)config["architectures"]?[0] ?? (string?)config["architecture"]) is { Length: > 0 } architecture
                    ? IdrakArchitectureCatalog.Decoder(architecture)?.Spec(config, [])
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

        if (SpecOf(model.Path) is not { } spec)
        {
            return IdrakLoadPlan.Unknown("Idrak could not read the model's spec.");
        }

        // The weights as they are stored, so the checkpoint is opened (its tensors' names and types; no weight is read).
        ICheckpointFormat format = PretrainedModel.FormatOf(model.Path, IdrakFamilies.Text);
        using ITensorStore stored = format.Open(format.Prepare(model.Path));
        return Plan(spec, device, context, stored);
    }

    /// <summary>Idrak's plan for <paramref name="spec"/> on <paramref name="device"/> (the steps of <see cref="PretrainedModel.Load"/>).</summary>
    public static IdrakLoadPlan Plan(DecoderSpec spec, Device device, int context, ITensorStore? stored = null)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(device);
        int tokens = Math.Min(Math.Max(1, context), spec.MaxPositions);
        WeightPlacementRequest request = AutoWeights.PlacementRequest(
            spec, tokens, device, device.Backend.AvailableMemory(), WeightPlacements.DefaultDeviceLayers, AutoWeights.DefaultHeadroom, stored, null);
        return Place(request, tokens, null);
    }

    /// <summary>
    /// Idrak's plan for the model at <paramref name="path"/> in each of <paramref name="formats"/> (null: as stored), with the
    /// cache its load would count (<see cref="AutoWeights.LayerCache"/>). A format Idrak cannot plan is Unknown, with its reason.
    /// </summary>
    /// <param name="placement">The user's placement, or null for Idrak's own choice.</param>
    public static IReadOnlyList<(IElementType? Weights, IdrakLoadPlan Plan)> PlanFormats(
        string path, DecoderSpec spec, Device device, int context, IWeightPlacement? placement, IReadOnlyList<IElementType?> formats, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(formats);
        ICheckpointFormat format = PretrainedModel.FormatOf(path, IdrakFamilies.Text);
        using ITensorStore stored = format.Open(format.Prepare(path));
        int tokens = Math.Min(Math.Max(1, context), spec.MaxPositions);
        long? free = device.Backend.AvailableMemory(); // once, so that the formats are compared fairly
        return [.. formats.Select(weights =>
        {
            ct.ThrowIfCancellationRequested();
            return (weights, PlanOne(weights));
        })];

        IdrakLoadPlan PlanOne(IElementType? weights)
        {
            WeightPlacementRequest? request = null;
            try
            {
                request = AutoWeights.PlacementRequest(
                    spec, tokens, device, free, WeightPlacements.DefaultDeviceLayers, AutoWeights.DefaultHeadroom, stored, weights);
                request = request with { LayerCacheBytes = AutoWeights.LayerCache(spec, tokens, request, KeyValueLayouts.DefaultLayout).Bytes };
                return Place(request, tokens, placement);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Streaming where the device cannot is Idrak's "does not fit"; anything else is not known.
                return new IdrakLoadPlan(ex is NotSupportedException ? MachineFitVerdict.DoesNotFit : MachineFitVerdict.Unknown, request, null, tokens, ex.Message);
            }
        }
    }

    // Where the layers go, by the placement the user or IDRAK_WEIGHT_PLACEMENT names, else Idrak's own choice.
    private static IdrakLoadPlan Place(WeightPlacementRequest request, int tokens, IWeightPlacement? chosen)
    {
        Device device = request.Device;
        string? named = Environment.GetEnvironmentVariable(WeightPlacements.PlacementVariable)?.Trim();
        IWeightPlacement places = chosen
            ?? WeightPlacements.All.FirstOrDefault(p => p.Name.Equals(named, StringComparison.OrdinalIgnoreCase)) ?? new WeightPlacements.AutoPlacement();
        WeightPlan? placement = device.IsGpu ? places.Place(request) : null;
        bool whole = placement is null ? request.Fits : !placement.Split && !placement.Stream;
        var plan = new IdrakLoadPlan(whole ? MachineFitVerdict.Fits : MachineFitVerdict.Tight, request, whole ? null : placement, tokens, string.Empty);
        string figures = $"{AutoWeights.Gigabytes(plan.NeededBytes)} for the weights and {tokens} tokens"
            + (plan.AvailableBytes is { } free ? $", of {AutoWeights.Gigabytes(free)} free" : string.Empty);
        return plan with { Summary = placement is null ? figures : $"{placement} ({figures})" };
    }
}
