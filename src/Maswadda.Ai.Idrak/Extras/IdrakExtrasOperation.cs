using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>The extras' name for the adapter base's model-free runner (<see cref="IdrakOperations"/>).</summary>
internal static class IdrakExtrasOperation
{
    public static Task<AiResult<T>> RunAsync<T>(
        IOperationTracker operations,
        ILogger logger,
        string title,
        string? detail,
        Func<IOperationHandle, CancellationToken, T> work,
        CancellationToken ct) =>
        IdrakOperations.RunAsync(operations, logger, title, detail, work, ct);

    public static AiResult<T> Run<T>(ILogger logger, string title, Func<T> work) => IdrakOperations.Run(logger, title, work);

    public static void RequireFile(string? path, string what) => IdrakOperations.RequireFile(path, what);

    public static void EnsureFolder(string outputPath) => IdrakOperations.EnsureFolder(outputPath);
}
