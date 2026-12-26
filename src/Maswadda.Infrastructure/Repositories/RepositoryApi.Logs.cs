using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// The log of a build. GitHub keeps logs on its storage servers and answers with a short-lived address there. That one
/// address is read without the token, only at the known storage hosts, over HTTPS, and it is not followed any further.
/// GitLab and Azure DevOps send the log itself; the same rule holds if a server sends Maswadda on.
/// </summary>
public sealed partial class RepositoryApi
{
    private const int MaxLog = 64 * 1024 * 1024;
    private const int MaxLogLine = 2_000;

    private static readonly TimeSpan LogTime = TimeSpan.FromSeconds(90);
    private static readonly string[] LogHosts = [".blob.core.windows.net", ".actions.githubusercontent.com"];

    /// <summary>The end of what was written between the two times, or of the whole log when nothing was.</summary>
    internal async Task<(string Text, bool IsCut)> GetLogEndAsync(RepositorySite site, string path, string right, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        Uri root = RootOf(site);
        bool sendsItself = site.Service != RepositoryService.GitHub;
        (string name, string build) = (site.Name, RepositoryWords.For(site.Service).Build);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(LogTime);
        try
        {
            (string? token, bool isSignIn) = await TokenAsync(site, null, time.Token).ConfigureAwait(false);
            Uri? stored;
            using (HttpRequestMessage ask = Request(site.Service, new Uri(root, path), token, isSignIn, null))
            using (HttpResponseMessage answer = await _http.SendAsync(site.Service == RepositoryService.AzureDevOps ? AsText(ask) : ask, time.Token).ConfigureAwait(false))
            {
                if (sendsItself && answer.StatusCode == HttpStatusCode.OK && answer.Content.Headers.ContentType?.MediaType != "text/html")
                {
                    await using Stream log = await answer.Content.ReadAsStreamAsync(time.Token).ConfigureAwait(false);
                    return await ReadEndAsync(log, from, to, time.Token).ConfigureAwait(false);
                }

                if (answer.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect))
                {
                    throw answer.StatusCode == HttpStatusCode.OK
                        ? new RepositoryException(RepositoryProblem.Failed, $"{name} sent an answer that Maswadda can't read. Open the {build} in the browser.")
                        : Failure(site, answer, token is not null, isSignIn, right);
                }

                stored = answer.Headers.Location is { } location ? new Uri(new Uri(root, path), location) : null;
            }

            if (stored is null || !IsLogHost(stored))
            {
                throw new RepositoryException(RepositoryProblem.Failed, $"{name} keeps this log on a server that Maswadda does not know. Open the {build} in the browser.");
            }

            using HttpRequestMessage request = RepositoryWeb.NewRequest(HttpMethod.Get, stored); // no token, and no other header that says who asks
            using HttpResponseMessage response = await _http.SendAsync(request, time.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new RepositoryException(RepositoryProblem.Failed, $"The log could not be read. {name} deletes logs after some time.");
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(time.Token).ConfigureAwait(false);
            return await ReadEndAsync(stream, from, to, time.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RepositoryException(RepositoryProblem.Offline, $"{name} did not send the log in time. Try again.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            if (ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError })
            {
                throw Unreachable(name, ex);
            }

            // The message of the error could hold the address, which works like a password for a while.
            throw new RepositoryException(RepositoryProblem.Offline, "The log could not be read. Check your internet connection and try again.");
        }
    }

    /// <summary>Azure DevOps gives a log as JSON, a ZIP file or text.</summary>
    private static HttpRequestMessage AsText(HttpRequestMessage request)
    {
        request.Headers.Accept.Clear();
        request.Headers.Accept.ParseAdd("text/plain");
        return request;
    }

    internal static bool IsLogHost(Uri address) =>
        address.IsAbsoluteUri && address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.UserInfo.Length == 0
        && LogHosts.Any(h => address.Host.EndsWith(h, StringComparison.OrdinalIgnoreCase));

    private static async Task<(string Text, bool IsCut)> ReadEndAsync(Stream stream, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        var step = new End();
        var all = new End();
        bool isInStep = false;
        var line = new StringBuilder();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        char[] part = new char[16_384];
        long read = 0;
        int count;
        while (read < MaxLog && (count = await reader.ReadAsync(part, ct).ConfigureAwait(false)) > 0)
        {
            read += count;
            for (int i = 0; i < count; i++)
            {
                if (part[i] == '\n')
                {
                    Take();
                }
                else if (line.Length < MaxLogLine)
                {
                    line.Append(part[i]);
                }
            }
        }

        Take();
        End end = step.IsEmpty ? all : step;
        (string text, bool isCut) = RepositoryJson.Text(end.ToString());
        return (text, isCut || end.IsCut || read >= MaxLog);

        void Take()
        {
            string text = line.ToString().TrimEnd('\r');
            line.Clear();
            Match stamp = Stamp().Match(text);
            if (stamp.Success && DateTimeOffset.TryParse(stamp.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at))
            {
                // A step's times have no parts of a second.
                isInStep = from is not null && at >= from && (to is null || at < to.Value.AddSeconds(1));
                text = StreamMark().Replace(text[stamp.Length..], string.Empty);
            }

            text = SectionMark().Replace(Colours().Replace(text, string.Empty), string.Empty);
            all.Add(text);
            if (isInStep)
            {
                step.Add(text);
            }
        }
    }

    [GeneratedRegex(@"\A\uFEFF?(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?Z) ?")]
    private static partial Regex Stamp();

    /// <summary>What GitLab writes after the time: which step and output a line is from ("00O ").</summary>
    [GeneratedRegex(@"\A\d\d[OE][+ ]?")]
    private static partial Regex StreamMark();

    /// <summary>What GitLab writes where a part of the log starts or ends.</summary>
    [GeneratedRegex(@"section_(?:start|end):\d+:[^\r]*\r?")]
    private static partial Regex SectionMark();

    /// <summary>The codes that colour a terminal.</summary>
    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex Colours();

    /// <summary>The last lines of a long text.</summary>
    private sealed class End
    {
        private readonly Queue<string> _lines = new();
        private int _length;

        public bool IsCut { get; private set; }

        public bool IsEmpty => _length == 0;

        public void Add(string line)
        {
            _lines.Enqueue(line);
            _length += line.Length + 1;
            while (_length > RepositoryJson.MaxText && _lines.Count > 1)
            {
                _length -= _lines.Dequeue().Length + 1;
                IsCut = true;
            }
        }

        public override string ToString() => string.Join('\n', _lines);
    }
}
