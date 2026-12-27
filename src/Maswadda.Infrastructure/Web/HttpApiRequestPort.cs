using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.Calendar;

namespace Maswadda.Infrastructure.Web;

/// <summary>
/// Sends the request of an API Request card. It follows redirects by itself, because the sign-in must not go to another
/// server, and it writes nothing to the log: addresses and headers can hold secrets.
/// </summary>
/// <param name="onlyThisComputer">Every connection is refused when the name leads to another computer after all.</param>
public sealed class HttpApiRequestPort(bool onlyThisComputer) : IApiRequestPort, IDisposable
{
    public const int MaxBodyBytes = 1024 * 1024;
    private const int MaxRedirects = 10;
    private const int MaxHeaderText = 8_000;

    private readonly HttpClient _http = Create(onlyThisComputer);

    /// <summary>
    /// Accepts any certificate, so it can connect to this computer only. It is a client of its own because connections are
    /// reused: one that was accepted here must never serve a request that asks for a valid certificate.
    /// </summary>
    private readonly HttpClient _localHttp = Create(onlyThisComputer: true, acceptsAnyCertificate: true);

    public HttpApiRequestPort()
        : this(onlyThisComputer: false)
    {
    }

    static HttpApiRequestPort()
    {
        // windows-1256 and other old encodings that servers still name.
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public Task<ApiAnswer> SendAsync(ApiCall call, CancellationToken ct = default) => SendAsync(call, before: null, ct);

    /// <param name="before">Called with the address before each request goes out, those after a redirect too. What it throws ends the call.</param>
    internal async Task<ApiAnswer> SendAsync(ApiCall call, Action<Uri>? before, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(call);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(call.Timeout);
        Uri address = call.Address;
        try
        {
            var clock = Stopwatch.StartNew();
            (string method, string? body, bool isSameServer, string note) = (call.Method, call.Body, true, string.Empty);
            for (int redirects = 0; ; redirects++)
            {
                before?.Invoke(address);
                using HttpRequestMessage request = Message(call, method, address, body, isSameServer);
                HttpClient client = call.AcceptLocalCertificate && address.IsLoopback ? _localHttp : _http;
                using HttpResponseMessage response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!call.FollowsRedirects || Redirect(response, address) is not { } next)
                {
                    return await AnswerAsync(response, note, clock, timeout.Token).ConfigureAwait(false);
                }

                bool becomesGet = response.StatusCode == HttpStatusCode.SeeOther ? method != "HEAD" : method == "POST" && response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Found;
                (string nextMethod, string? nextBody) = becomesGet ? ("GET", null) : (method, body);
                bool isSame = Uri.Compare(address, next, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
                string server = OutsideText.Clean(next.GetLeftPart(UriPartial.Authority), 300);
                string? refusal = redirects == MaxRedirects ? "Stopped after 10 redirects."
                    : !isSame && (nextBody is not null || nextMethod is not ("GET" or "HEAD" or "OPTIONS")) ? $"Not followed: a redirect that sends this {nextMethod} to another server, {server}."
                    : null;
                if (refusal is not null)
                {
                    return await AnswerAsync(response, refusal, clock, timeout.Token).ConfigureAwait(false);
                }

                isSameServer &= isSame;
                note = isSameServer ? $"Redirected to {OutsideText.Clean(next.AbsolutePath, 300)}." : $"Redirected to {server}, without the sign-in and other secret headers.";
                (address, method, body) = (next, nextMethod, nextBody);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ApiRequestException($"No complete answer within {call.Timeout.TotalSeconds:0} seconds.") { Reason = $"No answer in {call.Timeout.TotalSeconds:0} s" };
        }
        catch (HttpRequestException ex)
        {
            throw new ApiRequestException(Explain(ex, address, NameOf(call, address), call.AcceptLocalCertificate)) { Reason = ShortReason(ex) };
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or FormatException)
        {
            throw new ApiRequestException($"The connection to {NameOf(call, address)} broke before the answer was complete.") { Reason = "Connection broke" };
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _localHttp.Dispose();
    }

    internal static HttpClient Create(bool onlyThisComputer, bool acceptsAnyCertificate = false)
    {
        // A certificate that nobody checked must never be trusted outside this computer.
        ArgumentOutOfRangeException.ThrowIfEqual(acceptsAnyCertificate && !onlyThisComputer, true);
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            ActivityHeadersPropagator = null,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            RequestHeaderEncodingSelector = (_, _) => Encoding.UTF8,
            ResponseHeaderEncodingSelector = (_, _) => Encoding.UTF8
        };
        if (onlyThisComputer)
        {
            handler.UseProxy = false;
            handler.ConnectCallback = ConnectToThisComputerAsync;
            if (acceptsAnyCertificate)
            {
                handler.SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true };
            }
        }

        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    /// <summary>A name like "localhost" can be mapped to another computer, so the connected address decides.</summary>
    private static async ValueTask<Stream> ConnectToThisComputerAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            // Windows does not know names like shop.localhost; they always mean this computer.
            DnsEndPoint to = context.DnsEndPoint;
            bool isLocalName = to.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || to.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
            await socket.ConnectAsync(isLocalName ? new IPEndPoint(ListeningAddress(to.Port), to.Port) : to, ct).ConfigureAwait(false);
            if (socket.RemoteEndPoint is not IPEndPoint end || !IPAddress.IsLoopback(end.Address.IsIPv4MappedToIPv6 ? end.Address.MapToIPv4() : end.Address))
            {
                throw new IOException("Not this computer.");
            }

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Where a server of this computer listens. Windows tries ::1 first and gives up on it only after two seconds, which every new
    /// connection to a server on 127.0.0.1 alone would wait, and a load test would measure.
    /// </summary>
    private static IPAddress ListeningAddress(int port)
    {
        try
        {
            return IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(l => l.Port == port && (l.Address.Equals(IPAddress.IPv6Any) || l.Address.Equals(IPAddress.IPv6Loopback)))
                ? IPAddress.IPv6Loopback
                : IPAddress.Loopback;
        }
        catch (NetworkInformationException)
        {
            return IPAddress.Loopback;
        }
    }

    internal static HttpRequestMessage Message(ApiCall call, string method, Uri address, string? body, bool isSameServer)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), address);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body));
            request.Content.Headers.TryAddWithoutValidation("Content-Type", call.ContentType);
        }

        foreach (ApiHeader header in call.Headers)
        {
            // A Host header names the first server, so it is wrong for another one.
            bool stays = isSameServer || !(header.IsSecret || header.Name.Equals("Host", StringComparison.OrdinalIgnoreCase));
            bool isLength = header.Name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase);
            if (stays && !isLength && !request.Headers.TryAddWithoutValidation(header.Name, header.Value))
            {
                request.Content?.Headers.TryAddWithoutValidation(header.Name, header.Value);
            }
        }

        if (!request.Headers.NonValidated.Contains("User-Agent"))
        {
            // Some servers refuse a request without one.
            request.Headers.TryAddWithoutValidation("User-Agent", "Maswadda");
        }

        return request;
    }

    internal static Uri? Redirect(HttpResponseMessage response, Uri address)
    {
        if (response.StatusCode is not (HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            || response.Headers.Location is not { } location)
        {
            return null;
        }

        return Uri.TryCreate(address, location, out Uri? next) && (next.Scheme == Uri.UriSchemeHttp || next.Scheme == Uri.UriSchemeHttps) ? next : null;
    }

    private static async Task<ApiAnswer> AnswerAsync(HttpResponseMessage response, string note, Stopwatch clock, CancellationToken ct)
    {
        MediaTypeHeaderValue? type = response.Content.Headers.ContentType;
        string mediaType = OutsideText.Clean(type?.MediaType, 200);
        long? size = response.Content.Headers.ContentLength;
        string? body = null;
        bool isCut = false;
        if (mediaType.Length == 0 || IsText(mediaType))
        {
            (byte[] bytes, isCut) = await ReadAsync(response.Content, ct).ConfigureAwait(false);
            size = isCut ? size : bytes.Length;
            // Without a type, a zero byte is the sign of something that is not text.
            body = mediaType.Length == 0 && Array.IndexOf(bytes, (byte)0) >= 0 ? null : Decode(bytes, type?.CharSet);
        }

        clock.Stop();
        string? json = body is null || isCut ? null : ApiAnswerText.FormatJson(body);
        return new ApiAnswer
        {
            Status = (int)response.StatusCode,
            Reason = OutsideText.Clean(response.ReasonPhrase, 200),
            Milliseconds = clock.ElapsedMilliseconds,
            Size = size,
            MediaType = mediaType,
            Headers = [.. response.Headers.NonValidated.Concat(response.Content.Headers.NonValidated)
                .SelectMany(h => h.Value.Select(v => new ApiAnswerHeader(OutsideText.Clean(h.Key, 200), OutsideText.Clean(v, MaxHeaderText))))],
            Body = (json ?? body) is { } text ? OutsideText.Clean(text, text.Length, keepLines: true) : null,
            IsJson = json is not null,
            IsCut = isCut,
            Note = note
        };
    }

    private static bool IsText(string mediaType) =>
        mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
        || new[] { "json", "xml", "javascript", "yaml", "graphql", "x-www-form-urlencoded", "x-ndjson", "csv", "sql" }.Any(t =>
            mediaType.EndsWith("/" + t, StringComparison.OrdinalIgnoreCase) || mediaType.EndsWith("+" + t, StringComparison.OrdinalIgnoreCase) || mediaType.EndsWith("/x-" + t, StringComparison.OrdinalIgnoreCase));

    private static async Task<(byte[] Bytes, bool IsCut)> ReadAsync(HttpContent content, CancellationToken ct)
    {
        using var result = new MemoryStream();
        await using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            int room = MaxBodyBytes - (int)result.Length;
            result.Write(buffer, 0, Math.Min(read, room));
            if (read > room)
            {
                return (result.ToArray(), true);
            }
        }

        return (result.ToArray(), false);
    }

    private static string Decode(byte[] bytes, string? charset)
    {
        Encoding encoding = Encoding.UTF8;
        try
        {
            encoding = string.IsNullOrWhiteSpace(charset) ? encoding : Encoding.GetEncoding(charset.Trim('"', ' '));
        }
        catch (ArgumentException)
        {
            // An unknown name: UTF-8 is the best guess.
        }

        using var reader = new StreamReader(new MemoryStream(bytes), encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string NameOf(ApiCall call, Uri address) => call.IsAddressSecret && address == call.Address ? "The server" : address.Authority;

    /// <summary>Why there was no answer, in words that a load test counts.</summary>
    internal static string ShortReason(HttpRequestException ex) => ex.HttpRequestError switch
    {
        HttpRequestError.NameResolutionError => "Host not found",
        HttpRequestError.ConnectionError => "No connection",
        HttpRequestError.SecureConnectionError => "No secure connection",
        _ => "Not a valid answer"
    };

    private static string Explain(HttpRequestException ex, Uri address, string server, bool acceptsLocal) => ex.HttpRequestError switch
    {
        HttpRequestError.NameResolutionError => $"{server} was not found.",
        HttpRequestError.ConnectionError => $"No connection to {server}. Is the server running?",
        HttpRequestError.SecureConnectionError when address.IsLoopback && !acceptsLocal =>
            $"The certificate of {server} is not trusted. For your own test server, turn on \"Accept an invalid certificate for localhost\" under Options.",
        HttpRequestError.SecureConnectionError => $"No secure connection to {server}: its certificate is not valid, or it does not speak https.",
        HttpRequestError.ConfigurationLimitExceeded => "The headers of the answer are too large.",
        _ => $"{server} did not give a valid HTTP answer."
    };
}
