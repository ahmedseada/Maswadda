using Maswadda.Application.Launcher;
using Maswadda.LauncherHost;

namespace Maswadda.Infrastructure.Launcher;

/// <summary>Follows the log parts of one run, from the oldest that is there. It never keeps the host from renewing them.</summary>
internal sealed class LauncherOutput(string runFolder) : ILauncherOutput
{
    private const int MaxPerRead = 1024 * 1024;

    private readonly OutputLines _text = new();
    private readonly byte[] _buffer = new byte[64 * 1024];
    private FileStream? _file;
    private int _part;
    private bool _isWaiting;

    public IReadOnlyList<string> ReadNew()
    {
        List<string> lines = [];
        int total = 0;
        try
        {
            while (total < MaxPerRead)
            {
                int read = _file?.Read(_buffer) ?? 0;
                if (read > 0)
                {
                    total += read;
                    _text.Add(_buffer.AsSpan(0, read), lines);
                }
                else if (!OpenNext())
                {
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The files were just removed or renewed; the next call goes on.
        }

        // A question such as "Continue? " has no line end: show it when nothing follows.
        if (total > 0)
        {
            _isWaiting = _text.HasRest;
        }
        else if (_isWaiting)
        {
            _isWaiting = false;
            _text.Flush(lines);
        }

        return lines;
    }

    public void Dispose() => _file?.Dispose();

    private bool OpenNext()
    {
        int next = HostFiles.LogParts(runFolder).FirstOrDefault(p => p > _part);
        if (next == 0)
        {
            return false;
        }

        // The host opens the next part only after its last word in this one, so what is left here has to be read first.
        if (_file is not null && _file.Position < _file.Length)
        {
            return true;
        }

        _file?.Dispose();
        _file = null;
        _file = new FileStream(HostFiles.LogFile(runFolder, next), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
        _part = next;
        return true;
    }
}
