using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Maswadda.Application.Repositories;

namespace Maswadda.Infrastructure.Repositories;

/// <summary>
/// The log of a build. GitHub keeps logs on its storage servers and answers with a short-lived address there. That one
/// address is read without the token, only at GitHub's known storage hosts, over HTTPS, and it is not followed any further.
/// </summary>
public sealed partial class RepositoryApi
{
    private const int MaxLog = 64 * 1024 * 1024;
    private const int MaxLogLine = 2_000;

    private static readonly TimeSpan LogTime = TimeSpan.FromSeconds(90);
    private static readonly string[] LogHosts = [".blob.core.windows.net", ".actions.githubusercontent.com"];

    /// <summary>The end of what was written between the two times, or of the whole log when nothing was.</summary>
    internal async Task<(string Text, bool IsCut)> GetLogEndAsync(string path, string right, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct)
    {
        Uri root = RootOf(RepositoryService.GitHub);
        using var time = CancellationTokenSource.CreateLinkedTokenSource(ct);
        time.CancelAfter(LogTime);
        try
        {
            (string? token, bool isSignIn) = await TokenAsync(RepositoryService.GitHub, null, time.Token).ConfigureAwait(false);
            Uri? stored;
            using (HttpRequestMessage ask = Request(RepositoryService.GitHub, new Uri(root, path), token, null))
            using (HttpResponseMessage answer = await _http.SendAsync(ask, HttpCompletionOption.ResponseHeadersRead, time.Token).ConfigureAwait(false))
            {
                if (answer.StatusCode is not (HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect))
                {
                    throw answer.StatusCode == HttpStatusCode.OK
                        ? new RepositoryException(RepositoryProblem.Failed, "GitHub sent an answer that Maswadda can't read. Open the build in the browser.")
                        : Failure(RepositoryService.GitHub, answer, token is not null, isSignIn, right);
                }

                stored = answer.Headers.Location;
            }

            if (stored is null || !IsLogHost(stored))
            {
                throw new RepositoryException(RepositoryProblem.Failed, "GitHub keeps this log on a server that Maswadda does not know. Open the build in the browser.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, stored); // no token, and no other header that says who asks
            request.Headers.UserAgent.ParseAdd("Maswadda");
            using HttpResponseMessage response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, time.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new RepositoryException(RepositoryProblem.Failed, "The log could not be read. GitHub deletes logs after some time.");
            }

            await using Stream stream = await response.Content.ReadAsStreamAsync(time.Token).ConfigureAwait(false);
            return await ReadEndAsync(stream, from, to, time.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RepositoryException(RepositoryProblem.Offline, "GitHub did not send the log in time. Try again.");
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            // The message of the error could hold the address, which works like a password for a while.
            throw new RepositoryException(RepositoryProblem.Offline, "The log could not be read. Check your internet connection and try again.");
        }
    }

    private static bool IsLogHost(Uri address) =>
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
                text = text[stamp.Length..];
            }

            text = Colours().Replace(text, string.Empty);
            all.Add(text);
            if (isInStep)
            {
                step.Add(text);
            }
        }
    }

    [GeneratedRegex(@"\A\uFEFF?(\d{4}-\d\d-\d\dT\d\d:\d\d:\d\d(?:\.\d+)?Z) ?")]
    private static partial Regex Stamp();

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
