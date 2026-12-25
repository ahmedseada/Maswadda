namespace Maswadda.LauncherHost;

/// <summary>
/// The output of one run in numbered parts. Only the newest two are kept, so the log never grows past its limit while a
/// reader can go on from one part to the next.
/// </summary>
internal sealed class OutputLog : IDisposable
{
    private readonly string _folder;
    private readonly long _partSize;
    private FileStream _file;
    private int _part = 1;

    public OutputLog(string folder, long maxBytes)
    {
        _folder = folder;
        _partSize = Math.Max(4 * 1024, maxBytes / 2);
        _file = Open();
    }

    public void Write(ReadOnlySpan<byte> output)
    {
        try
        {
            if (_file.Length >= _partSize)
            {
                _file.Dispose();
                _part++;
                _file = Open();
                foreach (int old in HostFiles.LogParts(_folder).Where(p => p < _part - 1))
                {
                    File.Delete(HostFiles.LogFile(_folder, old));
                }
            }

            _file.Write(output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            // A full disk must not stop the app: its output still has to be read, or it would hang.
        }
    }

    public void Dispose() => _file.Dispose();

    // Without a buffer: what the app wrote is in the file at once, also when the host is killed.
    private FileStream Open() => new(HostFiles.LogFile(_folder, _part), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
}
