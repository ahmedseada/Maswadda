using Idrak.Abstraction.Generation;
using Idrak.Models;
using Maswadda.Application.Ai;
using Maswadda.Application.CodeCheck;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// Idrak implementation of <see cref="ICodeCheckModelPort"/> for the Checker and the staged writer, on E1's adapter base:
/// it runs the chat model the user chose, whatever the request's tier or purpose, and shows Idrak's load plan (<see cref="IdrakLoadPlanner"/>);
/// Idrak decides at the load whether it runs here. The model is leased from the shared <see cref="IdrakModelHost"/> (keep-alive, device choice)
/// and the run is visible in the activity tracker under "Code checker".
/// </summary>
public sealed class IdrakCodeCheckModel : IdrakAiServiceBase, ICodeCheckModelPort
{
    private const string FeatureName = "The code checker";

    public IdrakCodeCheckModel(IdrakAiContext ai)
        : base(ai)
    {
    }

    /// <inheritdoc />
    public AiModelReadiness CheckReadiness(AiModelTier tier, CodeModelPurpose purpose = CodeModelPurpose.Analyze) =>
        Evaluate(tier, purpose).Readiness;

    private (AiModelReadiness Readiness, DiscoveredIdrakModel? Model, DeviceChoice? Device) Evaluate(AiModelTier tier, CodeModelPurpose purpose, string? modelPath = null)
    {
        AppSettings settings = Settings;
        if (!settings.EnableAiFeatures)
        {
            return (AiModelReadiness.Unavailable(tier, AiGuidance.AiOff(FeatureName), null), null, null);
        }

        DiscoveredIdrakModel? chosen;
        try
        {
            // The chat model the user chose; the code model only when no chat model is installed.
            chosen = modelPath is null ? Ai.Locator.FindChatModel() ?? Ai.Locator.FindCodingModel()
                : Ai.Locator.DiscoverInstalledModels().FirstOrDefault(m => string.Equals(m.Path, modelPath, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.LogWarning(ex, "Checker model discovery failed.");
            return (AiModelReadiness.Unavailable(tier, $"Could not scan the models folder ({ex.Message}).", $"Check the models folder in {AiGuidance.SettingsPath}."), null, null);
        }

        if (chosen is not null)
        {
            DeviceChoice device = Ai.Readiness.DeviceFor(chosen);
            return (Ready(tier, chosen, device, Ai.Readiness.PlanFor(chosen)), chosen, device);
        }

        if (modelPath is not null)
        {
            return (AiModelReadiness.Unavailable(tier, "the model chosen here is not installed any more.", $"Choose another one, or download it in {AiGuidance.SettingsPath}."), null, null);
        }

        return (AiModelReadiness.Unavailable(tier, "no chat or coder model is installed.",
            $"Download Qwen3-0.6B (~1.4 GB) or a larger chat model in {AiGuidance.SettingsPath}."), null, null);
    }

    private AiModelReadiness Ready(AiModelTier tier, DiscoveredIdrakModel model, DeviceChoice device, IdrakLoadPlan plan)
    {
        string name = ShortName(model.Name);
        long weights = IdrakModelLocator.EstimateWeightBytes(model);
        int context = IdrakModelHost.ContextLength;

        // Idrak's plan, in its own words: the weights' format and memory it chose and, when the layers do not all fit the
        // device, its split (agent Q's test writer shows it).
        ModelPlacement placement = ModelPlacement.From(device.IsGpu ? device.Name : "CPU", plan.NeededBytes, plan.AvailableBytes,
            plan.Placement is { } split ? (split.Layers, split.DeviceLayers, split.Split || split.Stream) : null, plan.Summary);
        return new AiModelReadiness(tier, true, name, weights, plan.NeededBytes, plan.AvailableBytes, context, device.Describe(),
            $"{name} ({AiModelReadiness.FormatBytes(weights)}) on {device.Describe()} · {plan.Summary}.", null)
        {
            Placement = placement
        };
    }

    /// <inheritdoc />
    public async Task<AiResult<CodeModelReply>> GenerateAsync(CodeModelRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        (AiModelReadiness readiness, DiscoveredIdrakModel? model, _) = Evaluate(request.Tier, request.Purpose, request.ModelPath);
        if (!readiness.CanRun || model is null)
        {
            return AiResult<CodeModelReply>.Fail(readiness.StatusLine);
        }

        string name = ShortName(model.Name);
        using IOperationHandle op = Ai.Operations.Begin("Code checker", $"Loading {name}", 5);
        try
        {
            var progress = new Progress<double>(f => op.Report(5 + (35 * f), $"Loading {name} ({f:P0})"));
            AiModelSlot slot = model.Role == IdrakModelRole.Coding ? AiModelSlot.Coder : AiModelSlot.Chat;
            using ModelLease<PretrainedModel> lease = await Ai.Host.LeaseTextAsync(model.Path, progress, ct, slot).ConfigureAwait(false);
            op.Report(40, $"Generating with {name}");
            (string text, GenerationStats? stats, string? reason) = await IdrakChat.GenerateAsync(
                lease.Model,
                request.SystemPrompt,
                request.UserPrompt,
                Math.Clamp(request.MaxTokens, 16, 2048),
                request.Temperature,
                IdrakModelHost.ContextLength,
                ct,
                preview: request.Preview,
                think: request.Think).ConfigureAwait(false);
            double tokensPerSecond = stats?.TokensPerSecond ?? 0;
            Ai.Telemetry?.RecordGenerationMetrics(tokensPerSecond, name);

            if (string.IsNullOrWhiteSpace(text))
            {
                string empty = request.Think && reason == "length"
                    ? $"{name} was still thinking when its room for a reply ended. Check a smaller piece of code, or choose another model."
                    : $"{name} returned an empty reply.";
                op.Fail(empty);
                return AiResult<CodeModelReply>.Fail(empty);
            }

            op.Complete($"{name}: done");
            return AiResult<CodeModelReply>.Ok(new CodeModelReply(text, name, request.Tier, tokensPerSecond));
        }
        catch (OperationCanceledException)
        {
            op.Fail(AiGuidance.Cancelled("Code checker"));
            return AiResult<CodeModelReply>.Fail("Cancelled.");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Checker generation failed with {Model}.", name);
            string message = IdrakErrors.Failed("Code checker", ex);
            op.Fail(message, ex);
            return AiResult<CodeModelReply>.Fail(message);
        }
    }

    /// <summary>"Qwen/Qwen3-0.6B/c1899de289a0" → "Qwen3-0.6B": the last path segment that is not a snapshot hash.</summary>
    public static string ShortName(string name)
    {
        string[] parts = name.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = parts.Length - 1; i >= 0; i--)
        {
            string part = parts[i];
            bool isHash = part.Length is >= 8 and <= 64 && part.All(char.IsAsciiHexDigit);
            if (!isHash)
            {
                return part;
            }
        }

        return name;
    }
}
