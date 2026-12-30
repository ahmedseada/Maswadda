using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Deploy;

namespace Maswadda.DeployHost;

/// <param name="Code">0 when nothing answered.</param>
/// <param name="Failure">The number of an error that IIS or its module gave instead of the app, such as "500.30".</param>
/// <param name="Detail">The text of that error, only to tell its causes apart.</param>
internal sealed record ProbeAnswer(int Code, string? Failure = null, string Detail = "", bool TimedOut = false)
{
    /// <summary>A <see cref="Failure"/> that the log told before IIS did; <see cref="Detail"/> is then the kind of exception.</summary>
    public const string Ended = "ended";
}

internal interface IProbe
{
    Task<ProbeAnswer> AskAsync(IisBinding binding, Uri address, TimeSpan patience, CancellationToken ct);

    /// <summary>The start of a file that is given out as it is; null when there is no answer with 200.</summary>
    Task<byte[]?> ReadAsync(IisBinding binding, Uri address, TimeSpan patience, CancellationToken ct);
}

/// <summary>Asks a project for its first page, always on this computer, with the port and host name that its website listens to.</summary>
internal sealed partial class LoopbackProbe : IProbe
{
    private const int MostRead = 64 * 1024;

    public Task<ProbeAnswer> AskAsync(IisBinding binding, Uri address, TimeSpan patience, CancellationToken ct) => AskAsync(binding, address, patience, async (response, limit) =>
    {
        int code = (int)response.StatusCode;
        return code < 500 ? new ProbeAnswer(code) : Judge(code, response.Headers.Server.ToString(), Encoding.UTF8.GetString(await StartOfAsync(response, limit).ConfigureAwait(false)));
    }, timedOut => new ProbeAnswer(0, TimedOut: timedOut), ct);

    public Task<byte[]?> ReadAsync(IisBinding binding, Uri address, TimeSpan patience, CancellationToken ct) => AskAsync(binding, address, patience,
        async (response, limit) => response.StatusCode == HttpStatusCode.OK ? await StartOfAsync(response, limit).ConfigureAwait(false) : null, _ => null, ct);

    private static async Task<T> AskAsync<T>(IisBinding binding, Uri address, TimeSpan patience, Func<HttpResponseMessage, CancellationToken, Task<T>> read, Func<bool, T> nothing, CancellationToken ct)
    {
        IPAddress to = IPAddress.TryParse(binding.Address.Trim('[', ']'), out IPAddress? own) && !own.Equals(IPAddress.Any) && !own.Equals(IPAddress.IPv6Any) ? own : IPAddress.Loopback;
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectCallback = async (_, connect) =>
            {
                var socket = new Socket(to.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(to, binding.Port, connect).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
            // The certificate is for the name that others use. This only asks whether the app on this computer answers, and sends nothing.
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true }
        };
        using var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(patience);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("Maswadda");
            request.Headers.Accept.ParseAdd("text/html, */*;q=0.5");
            using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false);
            return await read(response, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return nothing(true);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            return nothing(false);
        }
    }

    /// <summary>An error of the app itself means that it runs. Only those of IIS and its module say that it does not.</summary>
    internal static ProbeAnswer Judge(int code, string server, string body)
    {
        if (OfIis().Match(body) is { Success: true } match && match.Groups["code"].Value.StartsWith(code.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            string number = match.Groups["code"].Value;
            return new ProbeAnswer(code, number == "500.0" ? "500" : number, body);
        }

        // Windows answers itself when no pool takes the request.
        return code == 503 && server.StartsWith("Microsoft-HTTPAPI", StringComparison.OrdinalIgnoreCase) ? new ProbeAnswer(code, "503", body) : new ProbeAnswer(code);
    }

    private static async Task<byte[]> StartOfAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] start = new byte[MostRead];
        int read = await stream.ReadAtLeastAsync(start, MostRead, throwOnEndOfStream: false, ct).ConfigureAwait(false);
        return start[..read];
    }

    [GeneratedRegex(@"HTTP Error (?<code>5\d\d(\.\d+)?)")]
    private static partial Regex OfIis();
}
