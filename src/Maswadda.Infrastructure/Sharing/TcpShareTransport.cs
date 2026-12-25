using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Maswadda.Application.Sharing;

namespace Maswadda.Infrastructure.Sharing;

/// <summary>
/// A direct, encrypted connection between two computers. Every message is its length in four bytes and then its bytes.
/// The certificate is made for one share; the guest knows its fingerprint from the link, so no other one passes.
/// </summary>
public sealed class TcpShareTransport : IShareTransport
{
    private const SslProtocols Protocols = SslProtocols.Tls12 | SslProtocols.Tls13;

    /// <summary>In certificates and greetings instead of the computer's name.</summary>
    private const string HostName = "shared-pad";

    public IShareListener Listen(IPAddress address, Func<IShareChannel, CancellationToken, Task> serve)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(serve);
        if (address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any))
        {
            throw new ArgumentException("A share listens on one address of this computer, not on all.", nameof(address));
        }

        return new Listener(address, serve);
    }

    public async Task<IShareChannel> ConnectAsync(ShareLink link, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(link);
        var socket = new Socket(link.Address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        SslStream? stream = null;
        try
        {
            await socket.ConnectAsync(link.Address, ct).ConfigureAwait(false);
            stream = new SslStream(new NetworkStream(socket, ownsSocket: true));
            await stream.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = HostName,
                    EnabledSslProtocols = Protocols,
                    CertificateChainPolicy = new X509ChainPolicy { RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true },
                    RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                        certificate is not null && ShareLink.Same(link.Fingerprint, ShareLink.FingerprintOf(certificate.GetRawCertData()))
                },
                ct).ConfigureAwait(false);
            return new Channel(stream, socket);
        }
        catch (Exception ex)
        {
            if (stream is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }

            socket.Dispose();
            ShareConnectProblem? problem = ex switch
            {
                AuthenticationException => ShareConnectProblem.OtherComputer,
                SocketException { SocketErrorCode: SocketError.ConnectionRefused } => ShareConnectProblem.Refused,
                SocketException { SocketErrorCode: SocketError.NetworkUnreachable or SocketError.NetworkDown } => ShareConnectProblem.NoRoute,
                SocketException or IOException => ShareConnectProblem.NoAnswer,
                _ => null
            };
            if (problem is { } known)
            {
                throw new ShareConnectException(known, ex);
            }

            throw;
        }
    }

    private static X509Certificate2 NewCertificate()
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={HostName}", key, HashAlgorithmName.SHA256);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 made = request.CreateSelfSigned(now.AddDays(-2), now.AddYears(1));

        // Windows' TLS cannot use a key that lives in memory only; read back, the key is in a file that goes with the certificate.
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    private sealed class Listener : IShareListener
    {
        /// <summary>Connections in all stages, so that a flood of half-open ones costs little.</summary>
        private const int MaxSockets = 40;

        private static readonly TimeSpan HandshakeTime = TimeSpan.FromSeconds(10);

        private readonly TcpListener _listener;
        private readonly Func<IShareChannel, CancellationToken, Task> _serve;
        private readonly X509Certificate2 _certificate;
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _accepting;
        private int _sockets;

        public Listener(IPAddress address, Func<IShareChannel, CancellationToken, Task> serve)
        {
            _serve = serve;
            _listener = new TcpListener(address, 0) { ExclusiveAddressUse = true };
            _listener.Start(MaxSockets);
            try
            {
                Address = (IPEndPoint)_listener.LocalEndpoint;
                _certificate = NewCertificate();
                Fingerprint = ShareLink.FingerprintOf(_certificate.RawData);
            }
            catch
            {
                _listener.Dispose();
                throw;
            }

            _accepting = Task.Run(AcceptAsync);
        }

        public IPEndPoint Address { get; }

        public string Fingerprint { get; }

        public async ValueTask DisposeAsync()
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            await _stop.CancelAsync().ConfigureAwait(false);
            _listener.Dispose();
            await _accepting.ConfigureAwait(false);
            for (int i = 0; i < 40 && Volatile.Read(ref _sockets) > 0; i++)
            {
                await Task.Delay(50).ConfigureAwait(false);
            }

            _certificate.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    Socket socket = await _listener.AcceptSocketAsync(_stop.Token).ConfigureAwait(false);
                    if (Interlocked.Increment(ref _sockets) > MaxSockets)
                    {
                        socket.Dispose();
                        Interlocked.Decrement(ref _sockets);
                        continue;
                    }

                    _ = Task.Run(() => ServeAsync(socket));
                }
                catch (SocketException)
                {
                    // One caller hung up before being answered.
                    await Task.Yield();
                }
                catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
            }
        }

        private async Task ServeAsync(Socket socket)
        {
            try
            {
                socket.NoDelay = true;
                var stream = new SslStream(new NetworkStream(socket, ownsSocket: true));
                await using (stream.ConfigureAwait(false))
                {
                    using (var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                    {
                        limit.CancelAfter(HandshakeTime);
                        await stream.AuthenticateAsServerAsync(
                            new SslServerAuthenticationOptions { ServerCertificate = _certificate, EnabledSslProtocols = Protocols }, limit.Token).ConfigureAwait(false);
                    }

                    var channel = new Channel(stream, socket);
                    await using (channel.ConfigureAwait(false))
                    {
                        await _serve(channel, _stop.Token).ConfigureAwait(false);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                // Somebody who does not speak this language, or who left.
            }
            finally
            {
                socket.Dispose();
                Interlocked.Decrement(ref _sockets);
            }
        }
    }

    private sealed class Channel(SslStream stream, Socket socket) : IShareChannel
    {
        private static readonly TimeSpan GoodbyeTime = TimeSpan.FromMilliseconds(500);

        public string Remote { get; } = socket.RemoteEndPoint is IPEndPoint remote ? remote.Address.ToString() : string.Empty;

        public async Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken ct)
        {
            byte[] framed = new byte[message.Length + 4];
            BinaryPrimitives.WriteInt32BigEndian(framed, message.Length);
            message.CopyTo(framed.AsMemory(4));
            await stream.WriteAsync(framed, ct).ConfigureAwait(false);
            await stream.FlushAsync(ct).ConfigureAwait(false);
        }

        public async Task<byte[]?> ReceiveAsync(Func<int> maxLength, CancellationToken ct)
        {
            byte[] head = new byte[4];
            if (await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct).ConfigureAwait(false) < head.Length)
            {
                return null;
            }

            int length = BinaryPrimitives.ReadInt32BigEndian(head);
            if (length <= 0 || length > maxLength())
            {
                throw new ShareProtocolException("A message of this length is not allowed.");
            }

            byte[] body = new byte[length];
            await stream.ReadExactlyAsync(body, ct).ConfigureAwait(false);
            return body;
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                // Closing with unread bytes would throw away the last message on its way to the other side.
                using var limit = new CancellationTokenSource(GoodbyeTime);
                await stream.ShutdownAsync().WaitAsync(limit.Token).ConfigureAwait(false);
                socket.Shutdown(SocketShutdown.Send);
                byte[] rest = new byte[1024];
                while (await socket.ReceiveAsync(rest, limit.Token).ConfigureAwait(false) > 0)
                {
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or InvalidOperationException)
            {
                // The other side is gone already.
            }

            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }
}
