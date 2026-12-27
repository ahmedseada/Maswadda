using System.Buffers;
using System.Diagnostics;
using System.Net;
using Maswadda.Application.ApiRequests;
using Maswadda.Application.LoadTests;
using Maswadda.Infrastructure.Web;

namespace Maswadda.Infrastructure.LoadTests;

/// <summary>
/// Sends one request over and over, on connections of its own that end with the test. Answers are read to their end and thrown away.
/// A redirect is followed only on the same host, and counts as a request.
/// </summary>
/// <param name="onlyThisComputer">The connection is refused when the name leads to another computer after all.</param>
internal sealed class HttpLoadSender(ApiCall call, bool onlyThisComputer) : ILoadSender
{
    private const int MaxRedirects = 10;

    private readonly HttpClient _http = HttpApiRequestPort.Create(onlyThisComputer, acceptsAnyCertificate: onlyThisComputer && call.AcceptLocalCertificate);

    public async Task<LoadAnswer?> SendAsync(LoadBudget budget, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(budget);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(call.Timeout);
        long start = Stopwatch.GetTimestamp();
        string? failure;
        try
        {
            (bool isSent, failure) = await SendAsync(budget, call.Method, call.Address, timeout.Token).ConfigureAwait(false);
            if (!isSent)
            {
                return null;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            failure = $"No answer in {call.Timeout.TotalSeconds:0} s";
        }
        catch (HttpRequestException ex) when (!ct.IsCancellationRequested)
        {
            failure = ex.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => "Host not found",
                HttpRequestError.ConnectionError => "No connection",
                HttpRequestError.SecureConnectionError => "No secure connection",
                _ => "Not a valid answer"
            };
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or FormatException)
        {
            ct.ThrowIfCancellationRequested(); // the stop broke the connection
            failure = "Connection broke";
        }

        return new LoadAnswer(Stopwatch.GetElapsedTime(start).TotalMilliseconds, failure);
    }

    public void Dispose() => _http.Dispose();

    private async Task<(bool IsSent, string? Failure)> SendAsync(LoadBudget budget, string method, Uri address, CancellationToken ct)
    {
        string? body = call.Body;
        bool isSameServer = true;
        for (int redirects = 0; ; redirects++)
        {
            if (!budget.Take())
            {
                return (false, null);
            }

            using HttpRequestMessage request = HttpApiRequestPort.Message(call, method, address, body, isSameServer);
            using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            await ReadToEndAsync(response.Content, ct).ConfigureAwait(false);
            if (HttpApiRequestPort.Redirect(response, address) is not { } next)
            {
                return (true, (int)response.StatusCode >= 400 ? $"Status {(int)response.StatusCode}" : null);
            }

            if (!string.Equals(next.IdnHost, address.IdnHost, StringComparison.OrdinalIgnoreCase))
            {
                return (true, "Redirect to another server");
            }

            if (redirects == MaxRedirects)
            {
                return (true, "Too many redirects");
            }

            if (response.StatusCode == HttpStatusCode.SeeOther ? method != "HEAD" : method == "POST" && response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Found)
            {
                (method, body) = ("GET", null);
            }

            // Another port or scheme of the host is another server: secret headers and a body stay here.
            isSameServer &= Uri.Compare(address, next, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
            if (!isSameServer && (body is not null || method is not ("GET" or "HEAD" or "OPTIONS")))
            {
                return (true, "Redirect to another server");
            }

            address = next;
        }
    }

    private static async Task ReadToEndAsync(HttpContent content, CancellationToken ct)
    {
        using Stream stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            while (await stream.ReadAsync(buffer, ct).ConfigureAwait(false) > 0)
            {
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
