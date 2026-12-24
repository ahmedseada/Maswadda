using Maswadda.Application.Ai;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;

namespace Maswadda.Ai.Idrak;

/// <summary>
/// The adapter base's runner for model-free work (the extras, transcoding, image tools): plug-ins registered, a tracked
/// operation, the work on a worker thread, cancellation and failures turned into an <see cref="AiResult{T}"/> with the
/// shared wording (<see cref="AiGuidance"/>) and a log entry. Model features use <see cref="IdrakAiServiceBase.RunAsync{T}"/>,
/// which adds the readiness gate and model resolution on top of the same contract.
/// </summary>
public static class IdrakOperations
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
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(work);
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
            op.Fail(AiGuidance.Cancelled(title));
            return AiResult<T>.Fail(AiGuidance.Cancelled(title));
        }
        catch (Exception ex) when (ex is InsufficientMemoryException or not OutOfMemoryException)
        {
            logger.LogWarning(ex, "{Operation} failed ({Detail}).", title, detail);
            op.Fail(IdrakErrors.Reason(ex), ex);
            return AiResult<T>.Fail(IdrakErrors.Failed(title, ex));
        }
    }

    /// <summary>Runs quick, synchronous work (no operation-bar entry) with the same error handling.</summary>
    public static AiResult<T> Run<T>(ILogger logger, string title, Func<T> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        try
        {
            IdrakPluginBootstrapper.EnsureRegistered(logger);
            return AiResult<T>.Ok(work());
        }
        catch (Exception ex) when (ex is InsufficientMemoryException or not OutOfMemoryException)
        {
            logger.LogDebug(ex, "{Operation} failed.", title);
            return AiResult<T>.Fail(IdrakErrors.Failed(title, ex));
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
