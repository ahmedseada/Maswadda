using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using Maswadda.Application.Sharing;

namespace Maswadda.App.Sharing;

/// <summary>
/// Windows starts a program for a clicked link. When Maswadda runs already, the new copy hands the link to it and ends.
/// Only programs of the same Windows user can reach the pipe, and a link only fills in the Join window.
/// </summary>
public static class JoinLinkPipe
{
    public static async Task<bool> HandOverAsync(string link, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(link);
        try
        {
            await using var pipe = new NamedPipeClientStream(".", NameFor(dataDirectory), PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(500);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(link.Trim()));
            await pipe.FlushAsync();
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static async Task ListenAsync(string dataDirectory, Action<string> open, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(open);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(NameFor(dataDirectory), PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(5));
                byte[] bytes = new byte[ShareLink.MaxLength];
                int length = await pipe.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, limit.Token).ConfigureAwait(false);
                string link = Encoding.UTF8.GetString(bytes, 0, length);
                if (ShareLink.LooksLikeOne(link))
                {
                    open(link);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
            {
                // Another copy of Maswadda has the pipe, or the sender went away.
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>One per data folder, so that a copy started for a test does not answer for the real one.</summary>
    private static string NameFor(string dataDirectory) =>
        "Maswadda.Join." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dataDirectory).ToUpperInvariant())))[..16];
}
