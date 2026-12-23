using System.Net;
using System.Net.Http;
using System.Text;
using Maswadda.Application.Giphy;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;

namespace Maswadda.Tests.Giphy;

/// <summary>Recorded GIPHY responses (tests never touch the network).</summary>
internal static class GiphyFixtures
{
    public static string Read(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Giphy", "Fixtures", name));
}

/// <summary>Fake HTTP: routes by path prefix, records every request, and can simulate network failures.</summary>
internal sealed class FakeGiphyHttpHandler : HttpMessageHandler
{
    private readonly List<(string PathPrefix, HttpStatusCode Status, byte[] Body, string ContentType)> _routes = [];

    public List<Uri> Requests { get; } = [];

    public bool ThrowNetworkError { get; set; }

    public FakeGiphyHttpHandler Json(string pathPrefix, string json, HttpStatusCode status = HttpStatusCode.OK)
    {
        _routes.Add((pathPrefix, status, Encoding.UTF8.GetBytes(json), "application/json"));
        return this;
    }

    public FakeGiphyHttpHandler Bytes(string pathPrefix, byte[] body, HttpStatusCode status = HttpStatusCode.OK, string contentType = "image/gif")
    {
        _routes.Add((pathPrefix, status, body, contentType));
        return this;
    }

    public int CountRequests(string pathPrefix) =>
        Requests.Count(r => r.AbsolutePath.StartsWith(pathPrefix, StringComparison.OrdinalIgnoreCase));

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Uri uri = request.RequestUri!;
        Requests.Add(uri);
        if (ThrowNetworkError)
        {
            throw new HttpRequestException("No such host is known.");
        }

        foreach ((string prefix, HttpStatusCode status, byte[] body, string contentType) in _routes)
        {
            if (uri.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                var content = new ByteArrayContent(body);
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                return Task.FromResult(new HttpResponseMessage(status) { Content = content });
            }
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}") });
    }
}

internal sealed class FakeGiphyKeyStore(string? key = "test-key-123") : IGiphyApiKeyStore
{
    public string? Key { get; set; } = key;

    public bool HasKey => !string.IsNullOrWhiteSpace(Key);

    public string? GetKey() => Key;

    public Task SaveKeyAsync(string? apiKey, CancellationToken ct = default)
    {
        Key = string.IsNullOrWhiteSpace(apiKey) ? null : apiKey.Trim();
        return Task.CompletedTask;
    }
}

internal sealed class GiphyFakeSettings : ISettingsService
{
    public AppSettings Current { get; private set; } = AppSettings.Default;

    public event Action<AppSettings>? SettingsChanged;

    public Task<AppSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(Current);

    public Task SaveAsync(AppSettings settings, CancellationToken ct = default)
    {
        Current = settings;
        SettingsChanged?.Invoke(settings);
        return Task.CompletedTask;
    }

    public Task<AppSettings> ResetToDefaultsAsync(CancellationToken ct = default)
    {
        Current = AppSettings.Default;
        return Task.FromResult(Current);
    }
}

/// <summary>Text assistant double: returns a canned rewrite and records what the model was given.</summary>
internal sealed class FakeTextAssistant(AiResult<string> reply) : IAiTextAssistant
{
    public List<(string Text, string Instruction)> Calls { get; } = [];

    public Task<AiResult<string>> SummarizeAsync(IReadOnlyList<string> texts, CancellationToken ct = default) =>
        Task.FromResult(AiResult<string>.NotConfigured());

    public Task<AiResult<string>> RewriteAsync(string text, string instruction, CancellationToken ct = default)
    {
        Calls.Add((text, instruction));
        return Task.FromResult(reply);
    }
}

/// <summary>In-memory GIPHY client for view-model tests.</summary>
internal sealed class FakeGiphyClient : IGiphyClient
{
    public List<GiphyQuery> Queries { get; } = [];

    public Func<GiphyQuery, GiphyResult<GiphyPage>> Responder { get; set; } = q => GiphyResult<GiphyPage>.Ok(
        new GiphyPage([GiphyTestItems.Gif("a"), GiphyTestItems.Gif("b")], q.Offset, 2));

    public Task<GiphyResult<GiphyPage>> GetPageAsync(GiphyQuery query, CancellationToken ct = default)
    {
        Queries.Add(query);
        return Task.FromResult(Responder(query));
    }

    public Task<GiphyResult<byte[]>> DownloadAsync(Uri mediaUrl, long maxBytes, CancellationToken ct = default) =>
        Task.FromResult(GiphyResult<byte[]>.Ok([0x47, 0x49, 0x46]));
}

internal static class GiphyTestItems
{
    public static GiphyItem Gif(string id, GiphyMediaKind kind = GiphyMediaKind.Gif) => new(
        id,
        kind,
        $"Item {id}",
        new Uri($"https://giphy.com/gifs/{id}"),
        "someone",
        "g",
        null,
        [
            new GiphyRendition("fixed_width_small", GiphyMediaFormat.Gif, new Uri($"https://media.giphy.com/media/{id}/100w.gif"), 100, 80, 1000),
            new GiphyRendition("original", GiphyMediaFormat.Gif, new Uri($"https://media.giphy.com/media/{id}/giphy.gif"), 400, 320, 50_000),
            new GiphyRendition("original_mp4", GiphyMediaFormat.Mp4, new Uri($"https://media.giphy.com/media/{id}/giphy.mp4"), 400, 320, 20_000)
        ]);
}
