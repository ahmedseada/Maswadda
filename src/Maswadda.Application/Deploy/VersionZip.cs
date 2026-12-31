using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace Maswadda.Application.Deploy;

/// <summary>A folder or file of a packed version, with its path from the version's folder, such as <c>wwwroot\index.html</c>.</summary>
/// <param name="Written">In UTC, to two seconds, as a zip file keeps it.</param>
public readonly record struct PackedEntry(string Path, bool IsFolder, long Bytes, DateTime Written);

/// <summary>What <see cref="VersionZip.Pack"/> made.</summary>
public sealed record PackResult(PackedFiles Packed, int Files, long Bytes);

/// <summary>
/// The published files of a version as one zip file, so that an export and its copy to a server are not thousands of small files. It is made,
/// and unpacked, in one pass: read, hashed and written at once. The hash is over the names, dates and content, so it finds every damage.
/// </summary>
public sealed class VersionZip : IDisposable
{
    /// <summary>Beside nothing else in the folder of the version.</summary>
    public const string FileName = "files.zip";

    /// <summary>Such a file is read as a whole, and several are open at the same time: for a small file the opening is what takes time.</summary>
    private const int Small = 1024 * 1024;

    private const int MaxFolders = 200_000;
    private const int WindowsLink = 0x400, UnixKind = 0xF000, UnixLink = 0xA000;
    private const string Damaged = "The packed files of this version are damaged. Export the card again, and copy the whole folder.";

    private static readonly int Workers = Math.Clamp(Environment.ProcessorCount, 2, 8);

    /// <summary>What is compressed already, so doing it again costs time and saves nothing.</summary>
    private static readonly HashSet<string> Compressed = new(StringComparer.OrdinalIgnoreCase)
    {
        ".br", ".gz", ".zst", ".zip", ".7z", ".rar", ".cab", ".nupkg", ".jar", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".avif", ".heic", ".woff", ".woff2",
        ".mp3", ".mp4", ".m4a", ".m4v", ".webm", ".ogg", ".mov", ".aac", ".flac", ".docx", ".xlsx", ".pptx", ".epub"
    };

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM¹", "COM²", "COM³",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT¹", "LPT²", "LPT³"
    };

    private readonly ZipArchive _zip;
    private readonly List<(PackedEntry Entry, ZipArchiveEntry Zipped)> _entries = [];

    private VersionZip(ZipArchive zip) => _zip = zip;

    public IEnumerable<PackedEntry> Entries => _entries.Select(e => e.Entry);

    // ---------------------------------------------------------------- packing

    /// <summary>Packs a folder. A cancel or a failure leaves an unfinished file, which is the caller's to delete.</summary>
    /// <param name="zip">A file that is not there yet.</param>
    /// <param name="look">Gets the path and content of each file while it is packed, so that nobody has to read it again. One of more than a megabyte comes without its content.</param>
    /// <param name="packed">Hears how many bytes were read since it was last asked.</param>
    /// <exception cref="DeployException">The folder has something that no version may have.</exception>
    public static PackResult Pack(string folder, string zip, Action<string, ReadOnlyMemory<byte>>? look = null, Action<long>? packed = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentException.ThrowIfNullOrEmpty(zip);
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        int from = folder.Length + 1, files = 0; // GetRelativePath would drop a dot at the end of a name
        long bytes = 0;
        using var hash = new Hash();
        using (var archive = new ZipArchive(new FileStream(zip, FileMode.CreateNew, FileAccess.Write, FileShare.None, Small), ZipArchiveMode.Create))
        {
            // Opened by several, written by one, in the order of the folder.
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            using var ready = new BlockingCollection<Task<Read>>(Workers * 4);
            Task reading = Task.Run(() =>
            {
                try
                {
                    foreach (FileSystemInfo entry in Walk(new DirectoryInfo(folder)))
                    {
                        if (WhyNot(entry.FullName[from..]) is { } why)
                        {
                            throw new DeployException(why); // before it is opened, which could fail with a riddle
                        }

                        ready.Add(Task.Run(() => Open(entry), stop.Token), stop.Token);
                    }
                }
                finally
                {
                    ready.CompleteAdding();
                }
            }, stop.Token);
            byte[] buffer = ArrayPool<byte>.Shared.Rent(Small);
            try
            {
                foreach (Task<Read> next in ready.GetConsumingEnumerable(ct))
                {
                    using Read read = next.GetAwaiter().GetResult();
                    string path = read.Entry.FullName[from..];
                    DateTime written = Rounded(read.Entry.LastWriteTimeUtc);
                    string name = path.Replace('\\', '/') + (read.Entry is DirectoryInfo ? "/" : string.Empty);
                    ZipArchiveEntry zipped = archive.CreateEntry(name, Compressed.Contains(Path.GetExtension(name)) ? CompressionLevel.NoCompression : CompressionLevel.Fastest);
                    zipped.LastWriteTime = new DateTimeOffset(DateTime.SpecifyKind(written, DateTimeKind.Unspecified), TimeSpan.Zero);
                    hash.Begin(name, written);
                    long length = 0;
                    if (read.Entry is FileInfo)
                    {
                        using Stream to = zipped.Open();
                        if (read.Content is { } content)
                        {
                            Write(content.AsSpan(0, read.Length));
                            look?.Invoke(path, content.AsMemory(0, read.Length));
                        }
                        else
                        {
                            look?.Invoke(path, default);
                            for (int count; (count = read.Stream!.Read(buffer, 0, Small)) > 0;)
                            {
                                ct.ThrowIfCancellationRequested();
                                Write(buffer.AsSpan(0, count));
                            }
                        }

                        files++;
                        bytes += length;

                        void Write(ReadOnlySpan<byte> part)
                        {
                            to.Write(part);
                            hash.Add(part);
                            length += part.Length;
                            packed?.Invoke(part.Length);
                        }
                    }

                    hash.End(length);
                }

                reading.GetAwaiter().GetResult();
            }
            finally
            {
                stop.Cancel();
                ArrayPool<byte>.Shared.Return(buffer);
                foreach (Task<Read> left in ready.GetConsumingEnumerable(CancellationToken.None))
                {
                    left.ContinueWith(t => t.Result.Dispose(), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
                }
            }
        }

        return new PackResult(new PackedFiles(hash.Result(), new FileInfo(zip).Length), files, bytes);
    }

    private static IEnumerable<FileSystemInfo> Walk(DirectoryInfo folder)
    {
        foreach (FileSystemInfo entry in folder.EnumerateFileSystemInfos("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false }))
        {
            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) && entry.LinkTarget is not null)
            {
                throw new DeployException($"“{entry.Name}” is a link to another place. A version may hold only files of its own.");
            }

            yield return entry;
            if (entry is DirectoryInfo inner)
            {
                foreach (FileSystemInfo below in Walk(inner))
                {
                    yield return below;
                }
            }
        }
    }

    private static Read Open(FileSystemInfo entry)
    {
        if (entry is not FileInfo file)
        {
            return new Read(entry, null, 0, null);
        }

        var stream = new FileStream(file.FullName, new FileStreamOptions { Mode = FileMode.Open, Access = FileAccess.Read, Share = FileShare.ReadWrite | FileShare.Delete, BufferSize = 0, Options = FileOptions.SequentialScan });
        if (stream.Length > Small)
        {
            return new Read(entry, null, 0, stream);
        }

        using (stream)
        {
            int length = (int)stream.Length;
            byte[] content = ArrayPool<byte>.Shared.Rent(Math.Max(1, length));
            return new Read(entry, content, stream.ReadAtLeast(content.AsSpan(0, length), length, throwOnEndOfStream: false), null);
        }
    }

    private sealed record Read(FileSystemInfo Entry, byte[]? Content, int Length, FileStream? Stream) : IDisposable
    {
        public void Dispose()
        {
            Stream?.Dispose();
            if (Content is not null)
            {
                ArrayPool<byte>.Shared.Return(Content);
            }
        }
    }

    // ---------------------------------------------------------------- reading

    /// <summary>Opens the packed files for reading only some of them. Close the stream by disposing this.</summary>
    /// <exception cref="DeployException">It is no such file, or it names something outside.</exception>
    public static VersionZip Open(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        VersionZip? zip = null;
        try
        {
            zip = new VersionZip(new ZipArchive(stream, ZipArchiveMode.Read));
            zip.Look();
            return zip;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException or NotSupportedException)
        {
            zip?.Dispose();
            stream.Dispose();
            throw new DeployException(Damaged, ex);
        }
        catch
        {
            zip?.Dispose();
            stream.Dispose();
            throw;
        }
    }

    /// <summary>Opens the packed files of this version. More than it states, or less, is refused before anything is written.</summary>
    public static VersionZip Open(Stream stream, DeployVersion version)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(version);
        if (stream.Length != version.Packed?.Bytes)
        {
            stream.Dispose();
            throw new DeployException(Damaged);
        }

        VersionZip zip = Open(stream);
        if (zip._entries.Count(e => !e.Entry.IsFolder) != version.Files || zip._entries.Sum(e => (decimal)e.Entry.Bytes) != version.Bytes)
        {
            zip.Dispose();
            throw new DeployException(Damaged);
        }

        return zip;
    }

    /// <summary>The names come from a file, and whoever unpacks it can be an administrator: each one must stay in the folder.</summary>
    private void Look()
    {
        HashSet<string> files = new(StringComparer.OrdinalIgnoreCase), folders = new(StringComparer.OrdinalIgnoreCase);
        foreach (ZipArchiveEntry zipped in _zip.Entries)
        {
            string name = zipped.FullName;
            bool isFolder = name.EndsWith('/');
            string path = (isFolder ? name[..^1] : name).Replace('/', '\\');
            if (name.Contains('\\') || WhyNot(path) is not null || (zipped.ExternalAttributes & WindowsLink) != 0 || ((zipped.ExternalAttributes >> 16) & UnixKind) == UnixLink)
            {
                throw new DeployException("The packed files have a name that would lead to another place or that Windows cannot have, so nothing was unpacked. Export the card again.");
            }

            bool isNew = isFolder ? folders.Add(path) : files.Add(path);
            if (!isNew || zipped.Length < 0 || (isFolder && (zipped.Length != 0 || folders.Count > MaxFolders)))
            {
                throw new DeployException(Damaged);
            }

            _entries.Add((new PackedEntry(path, isFolder, zipped.Length, DateTime.SpecifyKind(zipped.LastWriteTime.DateTime, DateTimeKind.Utc)), zipped));
        }

        if (files.Overlaps(folders) || files.Concat(folders).Any(f => Path.GetDirectoryName(f) is { Length: > 0 } above && !folders.Contains(above)))
        {
            throw new DeployException(Damaged);
        }
    }

    /// <summary>One file of it, which can be read back and forth; null when it is not there.</summary>
    public Stream? OpenFile(string path)
    {
        ZipArchiveEntry? zipped = _entries.FirstOrDefault(e => !e.Entry.IsFolder && string.Equals(e.Entry.Path, path, StringComparison.OrdinalIgnoreCase)).Zipped;
        if (zipped is null)
        {
            return null;
        }

        try
        {
            using Stream from = zipped.Open();
            var content = new MemoryStream((int)Math.Min(zipped.Length, Small * 64L));
            from.CopyTo(content);
            content.Position = 0;
            return content;
        }
        catch (InvalidDataException ex)
        {
            throw new IOException(Damaged, ex);
        }
    }

    /// <summary>Unpacks all into a folder that is new and empty, and says at the end whether everything is as it was packed.</summary>
    /// <param name="hash">What <see cref="Pack"/> said.</param>
    /// <param name="unpacked">Hears how many bytes were written since it was last asked.</param>
    /// <exception cref="DeployException">It is damaged. What is in the folder then must not be used.</exception>
    public void Unpack(string folder, string hash, Action<long>? unpacked = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        using var check = new Hash();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var ready = new BlockingCollection<(PackedEntry Entry, byte[] Content)>(Workers * 4);
        Task[] writing = [.. Enumerable.Range(0, Workers).Select(_ => Task.Factory.StartNew(Write, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))];
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Small);
        try
        {
            foreach ((PackedEntry entry, ZipArchiveEntry zipped) in _entries)
            {
                stop.Token.ThrowIfCancellationRequested();
                check.Begin(zipped.FullName, entry.Written);
                string target = Path.Combine(folder, entry.Path);
                if (entry.IsFolder)
                {
                    Directory.CreateDirectory(target);
                    check.End(0);
                    continue;
                }

                using Stream from = zipped.Open();
                if (entry.Bytes <= Small)
                {
                    byte[] content = ArrayPool<byte>.Shared.Rent((int)entry.Bytes + 1);
                    int length = from.ReadAtLeast(content.AsSpan(0, (int)entry.Bytes + 1), (int)entry.Bytes + 1, throwOnEndOfStream: false);
                    if (length != entry.Bytes)
                    {
                        throw new DeployException(Damaged);
                    }

                    check.Add(content.AsSpan(0, length));
                    ready.Add((entry, content), stop.Token);
                    unpacked?.Invoke(length);
                }
                else
                {
                    using (var to = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1))
                    {
                        long length = 0;
                        for (int count; (count = from.Read(buffer, 0, Small)) > 0;)
                        {
                            stop.Token.ThrowIfCancellationRequested();
                            if ((length += count) > entry.Bytes)
                            {
                                throw new DeployException(Damaged); // it never writes more than it said
                            }

                            check.Add(buffer.AsSpan(0, count));
                            to.Write(buffer, 0, count);
                            unpacked?.Invoke(count);
                        }

                        if (length != entry.Bytes)
                        {
                            throw new DeployException(Damaged);
                        }

                        to.Flush();
                        File.SetLastWriteTimeUtc(to.SafeFileHandle, entry.Written);
                    }
                }

                check.End(entry.Bytes);
            }
        }
        catch (InvalidDataException ex)
        {
            stop.Cancel();
            throw new DeployException(Damaged, ex);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // A file could not be written; the wait below says why.
        }
        catch
        {
            stop.Cancel();
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            ready.CompleteAdding();
            Task.WhenAll(writing).ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).GetAwaiter().GetResult();
        }

        Task.WhenAll(writing).GetAwaiter().GetResult();
        ct.ThrowIfCancellationRequested();
        if (!string.Equals(check.Result(), hash, StringComparison.OrdinalIgnoreCase))
        {
            throw new DeployException(Damaged);
        }

        void Write()
        {
            try
            {
                foreach ((PackedEntry entry, byte[] content) in ready.GetConsumingEnumerable(stop.Token))
                {
                    int length = (int)entry.Bytes;
                    using (Microsoft.Win32.SafeHandles.SafeFileHandle to = File.OpenHandle(Path.Combine(folder, entry.Path), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        RandomAccess.Write(to, content.AsSpan(0, length), 0);
                        File.SetLastWriteTimeUtc(to, entry.Written);
                    }

                    ArrayPool<byte>.Shared.Return(content);
                }
            }
            catch (OperationCanceledException)
            {
                // The one that reads stopped.
            }
            catch
            {
                stop.Cancel();
                throw;
            }
        }
    }

    public void Dispose() => _zip.Dispose();

    // ---------------------------------------------------------------- the rules

    /// <summary>Why a file or folder with this path cannot be in a version; null when it can.</summary>
    private static string? WhyNot(string path)
    {
        foreach (string part in path.Split('\\'))
        {
            if (part.Length is 0 or > 255 || part[^1] is '.' or ' ' || part.Any(c => c < ' ' || c is '/' or ':' or '"' or '<' or '>' or '|' or '*' or '?') || Reserved.Contains(part.Split('.')[0].TrimEnd()))
            {
                return $"“{path}” has a name that not every Windows can have. Give it another name in the project, and publish again.";
            }
        }

        return null;
    }

    /// <summary>As a zip file keeps a date: to two seconds, from 1980 to 2107.</summary>
    private static DateTime Rounded(DateTime utc) =>
        utc.Year < 1980 ? new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Utc) : utc.Year > 2107 ? new DateTime(2107, 12, 31, 23, 59, 58, DateTimeKind.Utc) : utc.AddTicks(-(utc.Ticks % (2 * TimeSpan.TicksPerSecond)));

    private sealed class Hash : IDisposable
    {
        private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public void Begin(string name, DateTime written)
        {
            byte[] text = Encoding.UTF8.GetBytes(name);
            Number(text.Length);
            _hash.AppendData(text);
            Number(written.Ticks);
        }

        public void Add(ReadOnlySpan<byte> content) => _hash.AppendData(content);

        public void End(long length) => Number(length);

        public string Result() => Convert.ToHexString(_hash.GetHashAndReset());

        public void Dispose() => _hash.Dispose();

        private void Number(long value) => _hash.AppendData(BitConverter.GetBytes(value));
    }
}
