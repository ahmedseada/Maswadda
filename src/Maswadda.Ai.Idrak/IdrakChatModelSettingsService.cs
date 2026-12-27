using Idrak.Abstraction;
using Idrak.Abstraction.Generation;
using Idrak.Models;
using Idrak.Models.Abstractions;
using Maswadda.Ai.Idrak.PadAgent;
using Maswadda.Application.Ai;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// <see cref="IChatModelSettingsPort"/> (M11): the sizes and the fit come from Idrak's plan (<see cref="IdrakLoadPlanner.PlanFormats"/>),
/// its load quantizes (<see cref="PretrainedOptions.Weights"/>), and <see cref="PretrainedModel.ConvertGguf"/> writes the copies.
/// </summary>
public sealed class IdrakChatModelSettingsService(IdrakAiContext ai, IdrakDeviceResolver devices, IdrakAiModelSetupService setup)
    : IdrakAiServiceBase(ai), IChatModelSettingsPort
{
    private readonly SemaphoreSlim _copying = new(1, 1);

    /// <summary>Writes a copy: Idrak's own conversion, except in tests.</summary>
    internal Func<string, string, IElementType, string> Convert { get; set; } =
        (source, destination, weights) => PretrainedModel.ConvertGguf(source, destination, weights, IdrakFamilies.Text);

    /// <summary>The free bytes where a file will be written, or null when that cannot be read.</summary>
    internal Func<string, long?> FreeDisk { get; set; } = FreeOn;

    /// <inheritdoc />
    public IReadOnlyList<string> Placements => IdrakWeights.Placements;

    /// <summary><paramref name="options"/> with what the user chose over them.</summary>
    internal static GenerationOptions With(GenerationOptions options, ChatAnswerSettings? chosen) => chosen is null or { IsDefault: true } ? options : options with
    {
        Temperature = chosen.Temperature ?? options.Temperature,
        TopP = chosen.TopP ?? options.TopP,
        TopK = chosen.TopK ?? options.TopK,
        RepeatPenalty = chosen.RepeatPenalty ?? options.RepeatPenalty,
        Seed = chosen.Seed ?? options.Seed,

        // A chat's own number is the room that is left: past it Idrak would forget the start of the conversation.
        NumPredict = chosen.LongestAnswer is not { } longest ? options.NumPredict : options.SlideContext ? Math.Min(longest, options.NumPredict) : longest
    };

    /// <inheritdoc />
    public ChatAnswerSettings Defaults(bool isAgent, bool think)
    {
        GenerationOptions options = isAgent
            ? IdrakPadAgentService.ReplyOptions(think, IdrakModelHost.ContextLength)
            : IdrakPadChatService.ReplyOptions(IdrakModelHost.ContextLength, IdrakModelHost.ContextLength);
        return new ChatAnswerSettings
        {
            Temperature = options.Temperature,
            TopP = options.TopP,
            TopK = options.TopK,
            RepeatPenalty = options.RepeatPenalty,
            Seed = options.Seed,
            LongestAnswer = isAgent ? options.NumPredict : null
        };
    }

    /// <inheritdoc />
    public async Task<AiResult<ChatModelFit>> ReadAsync(ChatModelTarget target, int? context, string? placement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        try
        {
            return await Task.Run(() => Read(target, context, placement, ct), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            return AiResult<ChatModelFit>.Fail(IdrakErrors.Reason(ex));
        }
    }

    private AiResult<ChatModelFit> Read(ChatModelTarget target, int? context, string? placement, CancellationToken ct)
    {
        string? path = target.Path ?? Ai.Readiness.ResolveModel(FeatureOf(target))?.Path;
        if (path is null)
        {
            return AiResult<ChatModelFit>.Fail(Ai.Readiness.Check(FeatureOf(target)).Message);
        }

        if (IdrakChatCardService.IsGone(path))
        {
            return AiResult<ChatModelFit>.Fail(IdrakChatCardService.ModelGone);
        }

        if (IdrakLoadPlanner.SpecOf(path) is not { } spec)
        {
            return AiResult<ChatModelFit>.Fail("Idrak could not read this model.");
        }

        ct.ThrowIfCancellationRequested();
        Device device = IdrakDeviceResolver.ToDevice(devices.ChooseFor(AiModelSlot.Chat));
        int most = spec.MaxPositions, usual = Math.Min(IdrakModelHost.ContextLength, most);
        IReadOnlyList<(IElementType? Weights, IdrakLoadPlan Plan)> plans = IdrakLoadPlanner.PlanFormats(
            path, spec, device, context ?? usual, IdrakWeights.PlacementNamed(placement), [null, .. IdrakWeights.Formats], ct);
        IdrakLoadPlan stored = plans[0].Plan;
        IReadOnlyList<(string Variant, WeightPlan? Placement, bool IsInUse)> copies = Ai.Host.CopiesOf(path);
        return AiResult<ChatModelFit>.Ok(new ChatModelFit(
            path,
            ModelNames.Of(path),
            [.. plans.Select(p => FormatOf(p.Weights, p.Plan))],
            usual,
            most,
            device.IsGpu ? device.Name.Split(" (")[0] : "the processor",
            device.IsGpu,
            stored.AvailableBytes,
            [.. Ai.Host.GetLoadedModels().Select(m => m.Name).Distinct()],
            Ai.Locator.DiscoverInstalledModels().Any(m => m.IsGguf && ModelSlotBindings.SamePath(m.Path, path)) || path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase),
            Kept(),
            DateTimeOffset.Now));

        WeightFormat FormatOf(IElementType? weights, IdrakLoadPlan plan)
        {
            var load = new ChatLoadSettings(weights?.Name, context, placement);
            string variant = load.IsDefault ? string.Empty : IdrakModelHost.Variant(load).ToUpperInvariant();
            (string Variant, WeightPlan? Placement, bool IsInUse)[] loaded = [.. copies.Where(c => c.Variant == variant)];
            bool isLoaded = loaded.Length > 0;
            WeightPlan? where = isLoaded ? loaded[0].Placement : plan.Placement;
            string name = weights?.Name.ToUpperInvariant()
                ?? (plan.Request?.Stored is { Count: > 0 } types ? $"As stored ({types.MaxBy(t => t.LayerBytes)!.Type.Name.ToUpperInvariant()})" : "As stored");
            return new WeightFormat(
                weights?.Name,
                name,
                plan.WeightBytes,
                isLoaded ? FitOf(true, where) : plan.Verdict switch
                {
                    MachineFitVerdict.Unknown => WeightFit.Unknown,
                    MachineFitVerdict.DoesNotFit => WeightFit.DoesNotFit,
                    // All on the device is what was asked, or there is no other place: it must hold the whole model.
                    _ when where is null && plan.Request is { Fits: false } => WeightFit.DoesNotFit,
                    MachineFitVerdict.Fits => WeightFit.Fits,
                    _ => FitOf(false, where)
                },
                isLoaded ? $"Loaded now. {where}".Trim() : plan.Summary,
                GainsNothing: weights is not null && stored.WeightBytes > 0 && plan.WeightBytes >= stored.WeightBytes,
                IsMixed: weights is not null && IdrakWeights.IsMixed(weights),
                IsLoaded: isLoaded);
        }

        static WeightFit FitOf(bool isLoaded, WeightPlan? where) =>
            where is null ? (isLoaded ? WeightFit.Fits : WeightFit.DoesNotFit)
            : where is { Split: true, DeviceLayers: 0 } ? WeightFit.OnProcessor
            : where.Split || where.Stream ? WeightFit.Partly : WeightFit.Fits;
    }

    /// <inheritdoc />
    public Task<AiResult<string>> UseAsync(
        ChatModelTarget target, string modelPath, ChatLoadSettings load, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(load);
        if (IdrakChatCardService.IsGone(modelPath))
        {
            return Task.FromResult(AiResult<string>.Fail(IdrakChatCardService.ModelGone));
        }

        if (Ai.Host.CopiesOf(modelPath).Any(c => c.IsInUse))
        {
            return Task.FromResult(AiResult<string>.Fail("This model is answering now. Wait for the answer or stop it, then press Use again."));
        }

        return RunAsync(FeatureOf(target), $"Loading {ModelNames.Of(modelPath)}", async run =>
        {
            string where;
            using (ModelLease<PretrainedModel> lease = await run.LeaseTextAsync(modelPath, chosen: load, dropWhenCancelled: true, loading: progress).ConfigureAwait(false))
            {
                where = lease.Model.Placement?.ToString() ?? "all layers on the device";
                await Ai.Settings.SaveAsync(
                    ChatModelChoices.With(Settings, modelPath, ChatModelChoices.Of(Settings, modelPath) with { Load = load }), CancellationToken.None).ConfigureAwait(false);
            }

            return AiResult<string>.Ok(where);
        }, ct, hasOwnModel: true);
    }

    /// <inheritdoc />
    public async Task<AiResult<string>> SaveCopyAsync(ModelCopyRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.ModelPath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || !File.Exists(request.ModelPath))
        {
            return AiResult<string>.Fail("Idrak can write a copy only of a GGUF model. It converts other models each time they are loaded.");
        }

        string name = request.Name.Trim();
        name = name.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) ? name[..^5].TrimEnd() : name;
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return AiResult<string>.Fail("Give the copy a name that Windows allows for a file.");
        }

        if (!await _copying.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
        {
            return AiResult<string>.Fail("Another copy is still being written. Idrak cannot stop it, also not after Cancel. Try again when it is done.");
        }

        Task<string>? writing = null;
        string? part = null;
        try
        {
            string folder = Path.GetFullPath(request.Folder ?? Path.Combine(Ai.Locator.GetDownloadsCacheDirectory(), "copies"));
            string file = Path.Combine(folder, name + ".gguf");
            if (File.Exists(file))
            {
                return AiResult<string>.Fail($"{file} is there already. Choose another name.");
            }

            if (FreeDisk(folder) is { } free && free <= request.Bytes)
            {
                return AiResult<string>.Fail($"The copy takes about {AiGuidance.FormatBytes(request.Bytes)}, and the disk has {AiGuidance.FormatBytes(free)} free.");
            }

            IElementType weights = IdrakWeights.Named(request.Weights)!;
            Directory.CreateDirectory(folder);

            // A name of this run alone: nobody else's file is written over or removed, and no list shows it half done.
            part = Path.Combine(folder, $"{name}.gguf.part-{Guid.NewGuid():N}");
            string to = part;
            using IOperationHandle op = Ai.Operations.Begin("Save a copy", name, 0);
            writing = Task.Run(() => Convert(request.ModelPath, to, weights), CancellationToken.None);
            try
            {
                string said = await writing.WaitAsync(ct).ConfigureAwait(false);
                Logger.LogInformation("{Said}", said);
                File.Move(part, file); // refuses to write over a file
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                op.Fail("Cancelled");
                return AiResult<string>.Fail("Cancelled. Idrak cannot stop a conversion, so it ends in the background, and its file is removed then.");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                op.Fail(ex.Message, ex);
                return AiResult<string>.Fail(IdrakErrors.Failed("Save a copy", ex));
            }

            Ai.Locator.Invalidate();
            if (Ai.Locator.DiscoverInstalledModels().All(m => !ModelSlotBindings.SamePath(m.Path, file)))
            {
                await setup.LinkFolderAsync(file, CancellationToken.None).ConfigureAwait(false); // a folder of the user's own
            }

            op.Complete("Saved");
            return AiResult<string>.Ok(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return AiResult<string>.Fail($"The copy could not be saved: {ex.Message}");
        }
        finally
        {
            _ = (writing ?? Task.CompletedTask).ContinueWith(
                ended =>
                {
                    _ = ended.Exception; // told above, or nobody waits for it any more
                    Remove(part);
                    _copying.Release();
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    // Only the file of this run; after a saved copy there is none.
    private void Remove(string? part)
    {
        try
        {
            if (part is not null)
            {
                File.Delete(part);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.LogWarning(ex, "The unfinished copy {File} could not be removed.", part);
        }
    }

    private static AiFeatureId FeatureOf(ChatModelTarget target) => target.IsAgent ? AiFeatureId.PadAgent : AiFeatureId.ChatCard;

    // The folder is the one ComputeResources.ConvertedCacheBytes names; Idrak has no list of what is in it.
    private static KeptConversions Kept()
    {
        string folder = Path.Combine(ComputeResources.CacheFolder, "converted");
        try
        {
            FileInfo[] files = Directory.Exists(folder) ? new DirectoryInfo(folder).GetFiles("*.gguf") : [];
            return new KeptConversions(folder, files.Length, files.Sum(f => f.Length));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new KeptConversions(folder, 0, 0);
        }
    }

    private static long? FreeOn(string folder)
    {
        try
        {
            return new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null; // a network folder: writing tells
        }
    }
}
