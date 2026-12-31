using System.Collections.Concurrent;
using System.Globalization;
using Maswadda.Application.Deploy;
using Maswadda.Application.Ports;
using Maswadda.Infrastructure.Configuration;

namespace Maswadda.Infrastructure.Deploy;

/// <summary>
/// <c>Deploy/&lt;card&gt;/&lt;project&gt;/&lt;version&gt;</c> in the data folder. A version gets its name as the last step, so a folder with
/// such a name is always whole. Only the newest stays; what there is to go back to is in IIS.
/// </summary>
public sealed class DeployFiles(MaswaddaStorageOptions options, IDateTimeProvider clock) : IDeployFiles
{
    public const int Kept = 1;

    /// <summary>In UTC, so that the names sort by date.</summary>
    private const string IdFormat = "yyyyMMdd-HHmmss-fff";

    /// <summary>What is being written or deleted; one that a crash left goes with the next version.</summary>
    private const string Unfinished = ".part-";

    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    /// <summary>The folders that are being read, how often, and whether each one is to go afterwards.</summary>
    private readonly Dictionary<string, (int Readers, bool Goes)> _held = new(StringComparer.OrdinalIgnoreCase);

    private string Root => Path.Combine(options.DataDirectory, "Deploy");

    public string FolderOf(Guid cardId, Guid projectId, string versionId)
    {
        ArgumentNullException.ThrowIfNull(versionId);
        return TimeOf(versionId) is null ? throw new ArgumentException("Not a version.", nameof(versionId)) : Path.Combine(ProjectFolder(cardId, projectId), versionId);
    }

    public Task<DeployVersion> AddAsync(Guid cardId, Guid projectId, string environment, Func<string, CancellationToken, Task> write, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(write);
        return OneByOneAsync(projectId, async () =>
        {
            string project = ProjectFolder(cardId, projectId);
            string making = Path.Combine(project, Unfinished + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(making);
                DeleteUnfinished(project, but: making);
                await write(making, ct).ConfigureAwait(false);
                (int files, long bytes) = Measure(making, ct);
                if (files == 0)
                {
                    throw new DeployException("Nothing was published: the folder is empty.");
                }

                DateTimeOffset at = NextTime(project);
                string id = at.UtcDateTime.ToString(IdFormat, CultureInfo.InvariantCulture);
                ct.ThrowIfCancellationRequested();
                await MoveAsync(making, Path.Combine(project, id), ct).ConfigureAwait(false);
                foreach (string old in Versions(project).Skip(Kept))
                {
                    DeleteOld(Path.Combine(project, old));
                }

                return new DeployVersion(id, at, environment, bytes, files);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new DeployException($"The published files could not be kept: {ex.Message}", ex);
            }
            finally
            {
                TryDelete(making);
                DeleteWhenEmpty(project);
                DeleteWhenEmpty(Path.GetDirectoryName(project)!);
            }
        }, ct);
    }

    public IDisposable Hold(Guid cardId, Guid projectId, string versionId)
    {
        string folder = FolderOf(cardId, projectId, versionId);
        lock (_held)
        {
            _held[folder] = _held.GetValueOrDefault(folder) is var held ? (held.Readers + 1, held.Goes) : default;
        }

        return new Holding(() =>
        {
            bool goes;
            lock (_held)
            {
                (int readers, goes) = _held[folder];
                if (readers > 1)
                {
                    _held[folder] = (readers - 1, goes);
                    return;
                }

                _held.Remove(folder);
            }

            if (goes)
            {
                _ = Task.Run(() => TryDelete(folder));
            }
        });
    }

    public Task DeleteAsync(Guid cardId, Guid projectId, string versionId, CancellationToken ct = default)
    {
        string folder = FolderOf(cardId, projectId, versionId);
        return OneByOneAsync(projectId, () => DeleteWhole(folder), ct);
    }

    public Task DeleteCardAsync(Guid cardId, CancellationToken ct = default) => Task.Run(async () =>
    {
        if (await DeleteWhole(CardFolder(cardId)).ConfigureAwait(false))
        {
            DeleteUnfinished(Root, but: string.Empty);
        }
    }, ct);

    private string CardFolder(Guid cardId) => Path.Combine(Root, cardId.ToString("N"));

    private string ProjectFolder(Guid cardId, Guid projectId) => Path.Combine(CardFolder(cardId), projectId.ToString("N"));

    private async Task<T> OneByOneAsync<T>(Guid projectId, Func<Task<T>> work, CancellationToken ct)
    {
        SemaphoreSlim gate = _gates.GetOrAdd(projectId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(work, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Renamed first: a version is there as a whole or not at all, also when the deleting stops in the middle.</summary>
    private static Task<bool> DeleteWhole(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return Task.FromResult(false);
        }

        string gone = Path.Combine(Path.GetDirectoryName(folder)!, Unfinished + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.Move(folder, gone);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DeployException($"It could not be deleted, because another program uses its files: {ex.Message}", ex);
        }

        TryDelete(gone);
        return Task.FromResult(true);
    }

    private void DeleteOld(string folder)
    {
        lock (_held)
        {
            if (_held.TryGetValue(folder, out (int Readers, bool Goes) held))
            {
                _held[folder] = held with { Goes = true };
                return;
            }
        }

        TryDelete(folder);
    }

    /// <summary>A virus scanner can hold a new file for a moment.</summary>
    private static async Task MoveAsync(string from, string to, CancellationToken ct)
    {
        for (int tries = 1; ; tries++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 10 && Directory.Exists(from))
            {
                await Task.Delay(100 * tries, ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Later than every version that is there, also after the clock was set back.</summary>
    private DateTimeOffset NextTime(string project)
    {
        DateTimeOffset now = clock.UtcNow.ToUniversalTime();
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
        return Versions(project).FirstOrDefault() is { } newest && TimeOf(newest) is { } last && last >= now ? last.AddMilliseconds(1) : now;
    }

    /// <summary>The newest first. Other folders are not ours to touch.</summary>
    private static List<string> Versions(string project) =>
        [.. new DirectoryInfo(project).EnumerateDirectories().Select(d => d.Name).Where(n => TimeOf(n) is not null).OrderDescending(StringComparer.Ordinal)];

    private static DateTimeOffset? TimeOf(string id) =>
        DateTimeOffset.TryParseExact(id, IdFormat, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? at : null;

    private static (int Files, long Bytes) Measure(string folder, CancellationToken ct)
    {
        (int files, long bytes) = (0, 0);
        foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            files++;
            bytes += file.Length;
        }

        return (files, bytes);
    }

    private static void DeleteUnfinished(string project, string but)
    {
        foreach (string left in Directory.EnumerateDirectories(project, Unfinished + "*").Where(f => f != but).ToList())
        {
            TryDelete(left);
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // In use; the next version tries again.
        }
    }

    private static void DeleteWhenEmpty(string folder)
    {
        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not empty any more.
        }
    }

    private sealed class Holding(Action end) : IDisposable
    {
        private Action? _end = end;

        public void Dispose() => Interlocked.Exchange(ref _end, null)?.Invoke();
    }
}
