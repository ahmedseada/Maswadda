using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Maswadda.Infrastructure.TestServers;

/// <summary>
/// The one port of this PC that the box may reach: a pipe that only this box and the user can open, joined with 127.0.0.1 and that port
/// and with nothing else. The program in the box can't choose where it leads.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class TestServerWayOut : IDisposable
{
    private const int MaxConnections = 128;
    private const int Waiting = 8;
    private const int Buffer = 64 * 1024;

    private readonly string _pipe;
    private readonly int _port;
    private readonly Action<string> _log;
    private readonly PipeSecurity _rights = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly SemaphoreSlim _room = new(MaxConnections);
    private bool _isSilent;

    public TestServerWayOut(string pipe, SecurityIdentifier box, int port, Action<string> log)
    {
        (_pipe, _port, _log) = (pipe, port, log);
        using var user = WindowsIdentity.GetCurrent();
        _rights.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        _rights.AddAccessRule(new PipeAccessRule(user.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        _rights.AddAccessRule(new PipeAccessRule(box, PipeAccessRights.ReadWrite, AccessControlType.Allow));
        NamedPipeServerStream first = Create(PipeOptions.FirstPipeInstance); // fails when another program took the name
        foreach (NamedPipeServerStream one in Enumerable.Range(1, Waiting - 1).Select(_ => Create()).Prepend(first).ToList())
        {
            _ = Task.Run(() => AcceptAsync(one));
        }
    }

    /// <summary>Also ends the connections that are open.</summary>
    public void Dispose() => _closing.Cancel();

    private NamedPipeServerStream Create(PipeOptions options = PipeOptions.None) => NamedPipeServerStreamAcl.Create(
        _pipe, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, options | PipeOptions.Asynchronous, Buffer, Buffer, _rights);

    private async Task AcceptAsync(NamedPipeServerStream pipe)
    {
        try
        {
            while (true)
            {
                try
                {
                    await _room.WaitAsync(_closing.Token).ConfigureAwait(false);
                    await pipe.WaitForConnectionAsync(_closing.Token).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    _room.Release();
                    await pipe.DisposeAsync().ConfigureAwait(false); // it left before it was served
                    pipe = Create();
                    continue;
                }

                NamedPipeServerStream taken = pipe;
                pipe = Create(); // before the taken one can end, so that the name stays ours
                _ = Task.Run(() => JoinAsync(taken));
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException)
        {
            // It closes.
        }
        finally
        {
            await pipe.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task JoinAsync(NamedPipeServerStream pipe)
    {
        try
        {
            await using (pipe.ConfigureAwait(false))
            {
                using var service = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
                try
                {
                    await service.ConnectAsync(IPAddress.Loopback, _port, _closing.Token).ConfigureAwait(false);
                    _isSilent = false;
                }
                catch (SocketException)
                {
                    if (!_isSilent)
                    {
                        _isSilent = true;
                        _log($"The site asked for port {_port} of this PC, but nothing answers at 127.0.0.1:{_port}.");
                    }

                    return;
                }

                NetworkStream stream = service.GetStream();
                await Task.WhenAny(pipe.CopyToAsync(stream, _closing.Token), stream.CopyToAsync(pipe, _closing.Token)).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
            // One of the two went away.
        }
        finally
        {
            _room.Release();
        }
    }
}
