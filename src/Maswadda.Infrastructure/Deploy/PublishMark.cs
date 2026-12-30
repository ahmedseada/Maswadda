using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Maswadda.Application.Deploy;

namespace Maswadda.Infrastructure.Deploy;

internal sealed record PublishedFile(string Path, long Bytes, long Written);

/// <param name="Versions">The files that Maswadda put there. While a swap is under way there are two lists: a crash leaves one or the other.</param>
internal sealed record FilledFolder(string Name, Guid ProjectId, List<List<PublishedFile>> Versions);

/// <summary>The two temporary folders of one publish: the new files, and the old ones while they are swapped.</summary>
/// <param name="Done">The new files are in place, so the old ones are only waste.</param>
internal sealed partial record PublishWork(string Id, string Name, string Computer, int Process, long Started, bool Done = false)
{
    private static readonly HashSet<string> Running = [];
    private static readonly (int Id, long Started) Me = OfThisProgram();

    public string NewIn(string root) => Path.Combine(root, $"{PublishMark.Prefix}-{Id}.new");

    public string OldIn(string root) => Path.Combine(root, $"{PublishMark.Prefix}-{Id}.old");

    public static PublishWork Start(string name)
    {
        var work = new PublishWork(Guid.NewGuid().ToString("N"), name, Environment.MachineName, Me.Id, Me.Started);
        lock (Running)
        {
            Running.Add(work.Id);
        }

        return work;
    }

    public void End()
    {
        lock (Running)
        {
            Running.Remove(Id);
        }
    }

    public bool IsValid() => Id is not null && IdPattern().IsMatch(Id) && Computer is not null && PublishPlaces.ProblemOfName(Name) is null;

    /// <summary>Nobody works on it any more. What another computer does can't be seen, so its folders stay.</summary>
    public bool IsLeft()
    {
        if (!string.Equals(Computer, Environment.MachineName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if ((Process, Started) == Me)
        {
            lock (Running)
            {
                return !Running.Contains(Id);
            }
        }

        try
        {
            using Process other = System.Diagnostics.Process.GetProcessById(Process);
            return other.StartTime.ToUniversalTime().Ticks != Started;
        }
        catch (ArgumentException)
        {
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return ex is InvalidOperationException; // ended just now, or it runs with more rights
        }
    }

    private static (int, long) OfThisProgram()
    {
        using Process me = System.Diagnostics.Process.GetCurrentProcess();
        return (me.Id, me.StartTime.ToUniversalTime().Ticks);
    }

    [GeneratedRegex("^[0-9a-f]{32}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdPattern();
}

/// <summary>
/// What Maswadda put into a root, in one hidden file there and never in the published folders, which may be websites.
/// Everybody can change the file, so names that are paths are dropped, and the files on the disk are always compared.
/// </summary>
internal sealed class PublishMark
{
    public const string Prefix = ".maswadda-publish";

    private const string FileName = Prefix + ".json";

    public List<FilledFolder> Folders { get; init; } = [];

    public List<PublishWork> Works { get; init; } = [];

    public FilledFolder? Find(string name) => Folders.Find(f => IisPlaces.Same(f.Name, name));

    /// <param name="folder">Null takes the name out.</param>
    public void Set(string name, FilledFolder? folder)
    {
        Folders.RemoveAll(f => IisPlaces.Same(f.Name, name));
        if (folder is not null)
        {
            Folders.Add(folder);
        }
    }

    /// <summary>An unreadable list counts as none: then nothing that is there is replaced.</summary>
    public static PublishMark Read(string root)
    {
        string path = Path.Combine(root, FileName);
        for (int tries = 1; ; tries++)
        {
            try
            {
                RefuseLink(path);
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                PublishMark? read = JsonSerializer.Deserialize<PublishMark>(file);
                return new PublishMark
                {
                    Folders = [.. (read?.Folders ?? []).Where(f => f is { Versions: not null } && PublishPlaces.ProblemOfName(f.Name) is null && f.Versions.All(v => v is not null && v.All(e => e?.Path is { Length: > 0 } p && !p.Contains((char)0))))],
                    Works = [.. (read?.Works ?? []).Where(w => w?.IsValid() == true)]
                };
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException)
            {
                return new PublishMark();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 10)
            {
                Thread.Sleep(20 * tries); // another Maswadda is just writing it
            }
        }
    }

    /// <summary>Whole or not at all. Only while the root is locked.</summary>
    public void Write(string root)
    {
        string path = Path.Combine(root, FileName), making = path + ".new";
        File.Delete(making);
        using (var file = new FileStream(making, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, this);
        }

        File.SetAttributes(making, FileAttributes.Hidden);
        for (int tries = 1; ; tries++)
        {
            try
            {
                File.Move(making, path, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 10)
            {
                Thread.Sleep(20 * tries); // somebody is just reading it
            }
        }
    }

    /// <summary>One at a time changes the list and the names in the root, also between programs and computers. Windows lets go of it after a crash.</summary>
    public static async Task<IDisposable> LockAsync(string root, TimeSpan limit, CancellationToken ct)
    {
        string path = Path.Combine(root, Prefix + ".lock");
        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                RefuseLink(path);
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Without the file there it is no other program: this user may not write here.
                TimeSpan waited = Stopwatch.GetElapsedTime(start);
                if (waited > limit || (waited > TimeSpan.FromSeconds(1) && !File.Exists(path)))
                {
                    throw new DeployException(File.Exists(path) ? $"Another program is putting files into {root}. Try again." : $"Windows does not let you write in {root}: {ex.Message}", ex);
                }
            }

            await Task.Delay(25, ct).ConfigureAwait(false);
        }
    }

    private static void RefuseLink(string path)
    {
        if (new FileInfo(path) is { Exists: true, LinkTarget: not null })
        {
            throw new DeployException($"{path} is a link to another place. Remove it first.");
        }
    }
}
