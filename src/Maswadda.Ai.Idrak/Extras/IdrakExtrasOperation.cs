using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak.Extras;

/// <summary>
/// The one wrapper every Idrak "extras" service runs its work through: plug-ins registered, a tracked operation in the
/// operation bar, the work on a worker thread, cancellation and failures turned into <see cref="AiResult{T}"/> with a
/// log entry.
/// </summary>
// WAVE2-MERGE: agent E's shared Idrak adapter base should absorb this helper (same contract: tracked operation,
// cancellation, error to AiResult) and the Extras services then switch to the base.
internal static class IdrakExtrasOperation
{
    /// <summary>Runs <paramref name="work"/> as a tracked operation titled <paramref name="title"/>.</summary>
    public static async Task<AiResult<T>> RunAsync<T>(
        IOperationTracker operations,
        ILogger logger,
        string title,
        string? detail,
        Func<IOperationHandle, CancellationToken, T> work,
        CancellationToken ct)
    {
        using IOperationHandle op = operations.Begin(title, detail, 0);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(logger);
            T value = await Task.Run(() => work(op, ct), ct).ConfigureAwait(false);
            op.Complete();
            return AiResult<T>.Ok(value);
        }
        catch (OperationCanceledException)
        {
            op.Fail($"{title} cancelled");
            return AiResult<T>.Fail($"{title} was cancelled.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogWarning(ex, "{Operation} failed ({Detail}).", title, detail);
            op.Fail(ex.Message, ex);
            return AiResult<T>.Fail($"{title} failed: {ex.Message}");
        }
    }

    /// <summary>Runs quick, synchronous work (no operation-bar entry) with the same error handling.</summary>
    public static AiResult<T> Run<T>(ILogger logger, string title, Func<T> work)
    {
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(logger);
            return AiResult<T>.Ok(work());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogDebug(ex, "{Operation} failed.", title);
            return AiResult<T>.Fail($"{title} failed: {ex.Message}");
        }
    }

    /// <summary>Throws <see cref="FileNotFoundException"/> with a readable message when <paramref name="path"/> is missing.</summary>
    public static void RequireFile(string? path, string what)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            throw new FileNotFoundException($"{what} not found: '{path}'.", path);
        }
    }

    /// <summary>Creates the folder of <paramref name="outputPath"/>.</summary>
    public static void EnsureFolder(string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Output path cannot be empty.", nameof(outputPath));
        }

        string? folder = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }
    }
}
