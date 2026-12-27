using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Maswadda.Application.TestServers;

namespace Maswadda.Infrastructure.TestServers;

/// <summary>Which port of the PC a server gets: the one the user wrote or none, else a free one.</summary>
internal static class TestServerPortChoice
{
    private const int Tries = 20;

    /// <summary>After a stop Windows keeps a port for a moment when connections were open.</summary>
    private static readonly TimeSpan ReleaseTime = TimeSpan.FromSeconds(3);

    /// <summary>Listens on 127.0.0.1 and, when the user opened the server to it, on the address in the network, with the same port.</summary>
    /// <param name="index">0 for HTTP, 1 for HTTPS.</param>
    /// <exception cref="TestServerException">The port that the user wrote can't be had.</exception>
    public static async Task<TcpListener[]> ListenAsync(TestServerStart start, int index, CancellationToken ct)
    {
        if (start.Network is { } network && (network.Equals(IPAddress.Any) || network.Equals(IPAddress.IPv6Any)))
        {
            throw new ArgumentException("A server listens on one address in the network, not on all.", nameof(start));
        }

        IPAddress[] addresses = start.Network is null ? [IPAddress.Loopback] : [IPAddress.Loopback, start.Network];
        if (start.Port is { } first)
        {
            return await ListenOnAsync(first + index, addresses, ct).ConfigureAwait(false);
        }

        int port = start.FirstPort == 0 ? 0 : start.FirstPort + index;
        for (int i = 0; ; i++)
        {
            try
            {
                return Listen(port, addresses);
            }
            catch (SocketException) when (i < Tries)
            {
                port = 0;
            }
        }
    }

    /// <summary>
    /// Asks Windows for every listener, because it lets a program take 127.0.0.1 of a port that another one of the same user has on all
    /// addresses, and then both would seem to work and one gets the other's visitors.
    /// </summary>
    public static bool IsTaken(int port) => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port);

    private static async Task<TcpListener[]> ListenOnAsync(int port, IPAddress[] addresses, CancellationToken ct)
    {
        for (long began = Stopwatch.GetTimestamp(); ; await Task.Delay(100, ct).ConfigureAwait(false))
        {
            if (IsTaken(port))
            {
                throw new TestServerException($"Port {port} is taken by another program or another Test Server, so nothing was started. Free it, or choose another one with “Port…” in the right-click menu.");
            }

            try
            {
                return Listen(port, addresses);
            }
            catch (SocketException ex)
            {
                if (Stopwatch.GetElapsedTime(began) > ReleaseTime)
                {
                    throw new TestServerException($"Windows does not give out port {port}, so nothing was started. It can be reserved for something else. Choose another one with “Port…” in the right-click menu.", ex);
                }
            }
        }
    }

    private static TcpListener[] Listen(int port, IPAddress[] addresses)
    {
        var all = new List<TcpListener>();
        try
        {
            foreach (IPAddress address in addresses)
            {
                var listener = new TcpListener(address, all.Count == 0 ? port : ((IPEndPoint)all[0].LocalEndpoint).Port) { ExclusiveAddressUse = true };
                all.Add(listener);
                listener.Start();
            }

            return [.. all];
        }
        catch
        {
            all.ForEach(l => l.Dispose());
            throw;
        }
    }
}
