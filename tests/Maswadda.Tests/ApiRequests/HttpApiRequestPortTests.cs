using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Maswadda.Application.ApiRequests;
using Maswadda.Infrastructure.Web;
using Xunit;

namespace Maswadda.Tests.ApiRequests;

/// <summary>Real HTTP over loopback.</summary>
public sealed class HttpApiRequestPortTests : IDisposable
{
    private readonly HttpApiRequestPort _http = new();

    public void Dispose() => _http.Dispose();

    [Theory]
    [InlineData("GET", null)]
    [InlineData("POST", "{\"a\":\"نص\"}")]
    [InlineData("PUT", "x")]
    [InlineData("PATCH", "x")]
    [InlineData("DELETE", null)]
    [InlineData("HEAD", null)]
    [InlineData("OPTIONS", null)]
    public async Task Method_Headers_AndBody_Arrive(string method, string? body)
    {
        using var server = new ApiRequestTestServer((_, _) => Task.CompletedTask);
        ApiAnswer answer = await _http.SendAsync(Call(server.Url + "/a?b=1", method, body, new ApiHeader("X-One", "1")));
        Assert.Equal(200, answer.Status);
        SeenRequest seen = Assert.Single(server.Seen);
        Assert.Equal((method, "/a?b=1", "1", "Maswadda", body ?? string.Empty), (seen.Method, seen.Url, seen.Headers["X-One"], seen.Headers["User-Agent"], seen.Body));
        Assert.Equal(body is null ? null : "application/json", seen.Headers.GetValueOrDefault("Content-Type"));
    }

    [Fact]
    public async Task Json_IsFormatted_AndCookiesAreNotKept()
    {
        using var server = new ApiRequestTestServer((_, response) =>
        {
            response.StatusCode = 404;
            response.Headers.Add("Set-Cookie", "s=1");
            return ApiRequestTestServer.WriteAsync(response, """{"name":"سارة","n":1.50}""");
        });
        ApiAnswer answer = await _http.SendAsync(Call(server.Url));
        await _http.SendAsync(Call(server.Url));
        Assert.Equal((404, true, "{\n  \"name\": \"سارة\",\n  \"n\": 1.50\n}"), (answer.Status, answer.IsJson, answer.Body));
        Assert.Contains(answer.Headers, h => h.Name == "Set-Cookie");
        Assert.All(server.Seen, s => Assert.False(s.Headers.ContainsKey("Cookie")));
    }

    [Fact]
    public async Task ALongAnswer_IsCut_AndABinaryOneIsNotShown()
    {
        using var server = new ApiRequestTestServer((seen, response) => seen.Url == "/long"
            ? ApiRequestTestServer.WriteAsync(response, new string('a', HttpApiRequestPort.MaxBodyBytes + 10), "text/plain")
            : ApiRequestTestServer.WriteAsync(response, "PNG", "image/png"));
        ApiAnswer cut = await _http.SendAsync(Call(server.Url + "/long"));
        Assert.True(cut.IsCut);
        Assert.Equal(HttpApiRequestPort.MaxBodyBytes, cut.Body!.Length);
        ApiAnswer binary = await _http.SendAsync(Call(server.Url + "/image"));
        Assert.Null(binary.Body);
        Assert.Equal("image/png", binary.MediaType);
    }

    [Fact]
    public async Task Cancel_AndTheTimeLimit_EndARequest()
    {
        using var server = new ApiRequestTestServer((_, _) => Task.Delay(TimeSpan.FromSeconds(20)));
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _http.SendAsync(Call(server.Url), cancel.Token));
        ApiRequestException late = await Assert.ThrowsAsync<ApiRequestException>(() => _http.SendAsync(Call(server.Url, timeout: 1)));
        Assert.Contains("within 1 second", late.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARedirect_TakesTheSignInOnlyToTheSameServer()
    {
        using var other = new ApiRequestTestServer((_, _) => Task.CompletedTask);
        using var server = new ApiRequestTestServer((seen, response) =>
        {
            if (seen.Url != "/end")
            {
                response.StatusCode = seen.Url == "/post" ? 307 : 302;
                response.Headers.Add("Location", seen.Url == "/same" ? "/end" : other.Url + "/there");
            }

            return Task.CompletedTask;
        });
        ApiHeader[] headers = [new("Authorization", "Bearer s3cret", true), new("X-Plain", "p")];

        await _http.SendAsync(Call(server.Url + "/same", headers: headers));
        Assert.Equal("Bearer s3cret", server.Seen.Last().Headers["Authorization"]);

        ApiAnswer away = await _http.SendAsync(Call(server.Url + "/away", headers: headers));
        SeenRequest there = Assert.Single(other.Seen);
        Assert.False(there.Headers.ContainsKey("Authorization"));
        Assert.Equal("p", there.Headers["X-Plain"]);
        Assert.Contains("without the sign-in", away.Note, StringComparison.Ordinal);

        ApiAnswer post = await _http.SendAsync(Call(server.Url + "/post", "POST", "private", headers));
        Assert.Equal(307, post.Status);
        Assert.Contains("Not followed", post.Note, StringComparison.Ordinal);
        Assert.Single(other.Seen);
    }

    [Fact]
    public async Task AnInvalidCertificate_IsAcceptedOnlyOnRequest_AndNoSecretAddressIsNamed()
    {
        using RSA key = RSA.Create(2048);
        using X509Certificate2 made = new CertificateRequest("CN=wrong", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1).CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using X509Certificate2 certificate = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using TcpClient client = await listener.AcceptTcpClientAsync();
                try
                {
                    await using var tls = new SslStream(client.GetStream());
                    await tls.AuthenticateAsServerAsync(certificate);
                    _ = await tls.ReadAsync(new byte[4096]);
                    await tls.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"));
                }
                catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException)
                {
                    // The client refused the certificate.
                }
            }
        });
        string url = $"https://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}/";
        Assert.Equal("ok", (await _http.SendAsync(Call(url, acceptLocal: true))).Body);

        // After the accepted connection, a strict request must still refuse.
        ApiRequestException refused = await Assert.ThrowsAsync<ApiRequestException>(() => _http.SendAsync(Call(url)));
        Assert.Contains("not trusted", refused.Message, StringComparison.Ordinal);
        ApiRequestException hidden = await Assert.ThrowsAsync<ApiRequestException>(() => _http.SendAsync(new ApiCall { Method = "GET", Address = new Uri(url), IsAddressSecret = true }));
        Assert.DoesNotContain("localhost:", hidden.Message, StringComparison.Ordinal);
    }

    private static ApiCall Call(string url, string method = "GET", string? body = null, params ApiHeader[] headers) =>
        new() { Method = method, Address = new Uri(url), Body = body, ContentType = body is null ? null : "application/json", Headers = headers };

    private static ApiCall Call(string url, int timeout) => new() { Method = "GET", Address = new Uri(url), Timeout = TimeSpan.FromSeconds(timeout) };

    private static ApiCall Call(string url, bool acceptLocal) => new() { Method = "GET", Address = new Uri(url), AcceptLocalCertificate = acceptLocal };
}
