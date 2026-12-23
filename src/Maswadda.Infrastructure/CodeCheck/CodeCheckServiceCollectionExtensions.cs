using Maswadda.Application.CodeCheck;
using Maswadda.Application.Ports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Maswadda.Application.Models;

namespace Maswadda.Infrastructure.CodeCheck;

/// <summary>Model-free fallback: reports "can't run" with the fix so the Checker uses its rule-based modes.</summary>
public sealed class NoOpCodeCheckModel : ICodeCheckModelPort
{
    public AiModelReadiness CheckReadiness(AiModelTier tier, CodeModelPurpose purpose = CodeModelPurpose.Analyze) =>
        AiModelReadiness.Unavailable(tier, "The local AI layer (Idrak) is not configured.", "Rule-based checks still work; install Maswadda with Idrak for model checks.");

    public Task<AiResult<CodeModelReply>> GenerateAsync(CodeModelRequest request, CancellationToken ct = default) =>
        Task.FromResult(AiResult<CodeModelReply>.NotConfigured());
}

/// <summary>Registers the Checker's UI-free services (task packet, checker, snippet writer, executors).</summary>
public static class CodeCheckServiceCollectionExtensions
{
    /// <summary>
    /// Adds the read-only file reader, packet builder, checker, goal drafter, snippet writer and the executor registry.
    /// The model port is a NoOp unless <c>AddMaswaddaIdrakAi</c> registers the Idrak one (call order does not matter).
    /// </summary>
    public static IServiceCollection AddMaswaddaCodeCheck(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRepoFileReader, LinkedFolderFileReader>();
        services.TryAddSingleton<ICodeCheckModelPort, NoOpCodeCheckModel>();
        services.TryAddSingleton<CodeTaskPacketBuilder>();
        services.TryAddSingleton(sp => new CodeTaskChecker(sp.GetService<ICodeCheckModelPort>()));
        services.TryAddSingleton(sp => new CodeTaskGoalDrafter(sp.GetService<IAiTextAssistant>()));
        services.TryAddSingleton(sp => new SnippetSyntaxChecker(sp.GetService<ICodeSyntaxVerifierPort>()));
        services.TryAddSingleton(sp => new SnippetWriter(sp.GetService<ICodeCheckModelPort>(), sp.GetRequiredService<SnippetSyntaxChecker>()));

        // Extension point: executors add themselves (TryAddEnumerable<ICodeTaskExecutor>). The staged multi-file writer
        // (agent P, AddMaswaddaStagedWriter) is the first real one; it replaced the hidden PlannedAdapterAgentExecutor stub.
        services.TryAddSingleton<CodeTaskExecutorRegistry>();
        return services;
    }
}
