namespace Maswadda.Application.Deploy;

/// <summary>The files of a published version, whether they are in a folder or in its zip file. It reads only what it is asked for.</summary>
public sealed class PublishedFiles : IDisposable
{
    private readonly string _folder;
    private readonly VersionZip? _zip;
    private readonly Dictionary<string, long> _lengths = new(StringComparer.OrdinalIgnoreCase);

    private PublishedFiles(string folder, VersionZip? zip, IEnumerable<(string Name, long Length)> top)
    {
        (_folder, _zip) = (folder, zip);
        foreach ((string name, long length) in top)
        {
            _lengths[name] = length;
        }
    }

    /// <summary>The names of the files that are in no folder of it.</summary>
    public IReadOnlyCollection<string> Top => _lengths.Keys;

    /// <param name="place">A folder or a zip file, see <see cref="DeployVersion.FilesIn"/>.</param>
    /// <returns>Null when there is nothing.</returns>
    /// <exception cref="DeployException">The zip file is damaged.</exception>
    public static PublishedFiles? Open(string? place)
    {
        if (Directory.Exists(place))
        {
            return new PublishedFiles(place, null, new DirectoryInfo(place).EnumerateFiles().Select(f => (f.Name, f.Length)));
        }

        if (!File.Exists(place))
        {
            return null;
        }

        VersionZip zip = VersionZip.Open(new FileStream(place, FileMode.Open, FileAccess.Read, FileShare.Read));
        return new PublishedFiles(string.Empty, zip, zip.Entries.Where(e => !e.IsFolder && !e.Path.Contains('\\')).Select(e => (e.Path, e.Bytes)));
    }

    /// <summary>Of a file at the top; null when it is not there.</summary>
    public long? LengthOf(string name) => _lengths.TryGetValue(name, out long length) ? length : null;

    /// <summary>It can be read back and forth.</summary>
    public Stream OpenFile(string path) =>
        _zip is null ? File.OpenRead(Path.Combine(_folder, path)) : _zip.OpenFile(path) ?? throw new FileNotFoundException("It is not in the packed files.", path);

    public string ReadText(string path)
    {
        using var reader = new StreamReader(OpenFile(path));
        return reader.ReadToEnd();
    }

    public void Dispose() => _zip?.Dispose();
}
