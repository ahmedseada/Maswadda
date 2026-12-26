using Maswadda.Application.Workspaces;

namespace Maswadda.Application.StagedWriting;

/// <summary>A file's content when staging started: known (bytes, or null when it did not exist) or not kept.</summary>
public readonly record struct BaseContent(bool IsKnown, byte[]? Bytes)
{
    public static BaseContent Unknown => new(false, null);

    public static BaseContent Of(byte[]? bytes) => new(true, bytes);
}

/// <summary>
/// The merge base the staged writer needs on top of the shared <see cref="IIsolatedWorkspace"/> (whose diff compares
/// with the user's folder as it is NOW): what each file held when staging started, so Apply can tell "changed in your
/// folder since staging" from "changed in staging" and merge both. It copies nothing up front. A file's base is:
/// the bytes kept before the writer first changed it; else the staging file while it is untouched since staging (its
/// write time is not after the staging moment, as checkout and copy leave it); else the user's file while it is
/// untouched since staging; otherwise it is unknown (both sides changed a file nobody kept), and Apply then refuses
/// to merge silently.
/// </summary>
public sealed class StagingBaseline
{
    private readonly IIsolatedWorkspace _workspace;
    private readonly Dictionary<string, byte[]?> _kept = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public StagingBaseline(IIsolatedWorkspace workspace, DateTime stagedAtUtc)
    {
        _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
        StagedAtUtc = stagedAtUtc;
    }

    /// <summary>When the staging copy was complete.</summary>
    public DateTime StagedAtUtc { get; }

    /// <summary>The base of <paramref name="relativePath"/>; <paramref name="change"/> is the workspace's change kind for it, when known.</summary>
    public async Task<BaseContent> ReadAsync(string relativePath, WorkspaceChangeKind? change = null, CancellationToken ct = default)
    {
        string key = Normalize(relativePath);
        lock (_gate)
        {
            if (_kept.TryGetValue(key, out byte[]? kept))
            {
                return BaseContent.Of(kept);
            }
        }

        if (change == WorkspaceChangeKind.Added)
        {
            return BaseContent.Of(null);
        }

        string staged = StagedWritingSession.ResolveInside(_workspace.RootPath, key);
        string real = StagedWritingSession.ResolveInside(_workspace.SourceFolder, key);
        bool stagedExists = File.Exists(staged);
        bool realExists = File.Exists(real);

        // A file that is known to have changed is no base, whatever its time says: a tool can keep an old time, and Windows
        // rounds the time of a file down, so one written right after staging can look older.
        if (stagedExists && change != WorkspaceChangeKind.Modified && File.GetLastWriteTimeUtc(staged) <= StagedAtUtc)
        {
            return Keep(key, await FileBytes.ReadOrNullAsync(staged, ct).ConfigureAwait(false));
        }

        if (realExists && File.GetLastWriteTimeUtc(real) <= StagedAtUtc)
        {
            return Keep(key, await FileBytes.ReadOrNullAsync(real, ct).ConfigureAwait(false));
        }

        if (!realExists && (!stagedExists || change != WorkspaceChangeKind.Modified))
        {
            return BaseContent.Of(null); // new in staging (or gone on both sides)
        }

        return BaseContent.Unknown;
    }

    /// <summary>Keeps the current base of a file before the writer changes it (call before every write).</summary>
    public async Task KeepAsync(string relativePath, CancellationToken ct = default)
    {
        BaseContent content = await ReadAsync(relativePath, null, ct).ConfigureAwait(false);
        if (content.IsKnown)
        {
            Keep(Normalize(relativePath), content.Bytes);
        }
    }

    private BaseContent Keep(string key, byte[]? bytes)
    {
        lock (_gate)
        {
            _kept.TryAdd(key, bytes);
            return BaseContent.Of(_kept[key]);
        }
    }

    private static string Normalize(string relativePath) => relativePath.Replace('\\', '/').TrimStart('/');
}
