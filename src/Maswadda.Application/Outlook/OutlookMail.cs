using System.Text.RegularExpressions;

namespace Maswadda.Application.Outlook;

/// <summary>A mail folder, by the ids Outlook gives it. The card stores only this, never mail.</summary>
public sealed record OutlookMailFolder(string EntryId, string StoreId, string Name, int Depth = 0);

/// <summary>One line of the mail list. Held in memory only.</summary>
public sealed record OutlookMailHeader(string EntryId, string StoreId, string Subject, string Sender, DateTime Received, bool IsUnread);

/// <summary>Some lines of a folder, newest first. <see cref="Next"/> is where the next part starts; null at the end.</summary>
public sealed record OutlookMailPage(string FolderName, IReadOnlyList<OutlookMailHeader> Messages, int? Next);

/// <summary>One message as plain text. Attachments are names only. Held in memory only.</summary>
public sealed record OutlookMailMessage(
    string Subject, string Sender, string SenderAddress, DateTime Received, string Body, bool IsCut, IReadOnlyList<string> Attachments);

/// <summary>
/// The mail of classic Outlook, read only: nothing here can send, answer, delete, move or mark a message as read.
/// Outlook may show its own security question, so a call can wait for the user.
/// </summary>
public interface IOutlookMailPort
{
    Task<OutlookResult<IReadOnlyList<OutlookMailFolder>>> GetFoldersAsync(CancellationToken ct = default);

    /// <param name="folder">Null for the Inbox of the default account.</param>
    /// <param name="search">Words to find in the subject or the sender; empty for all mail.</param>
    /// <param name="mayStart">True only when the user clicked to open Outlook.</param>
    Task<OutlookResult<OutlookMailPage>> GetPageAsync(OutlookMailFolder? folder, string search, int start, bool mayStart, CancellationToken ct = default);

    Task<OutlookResult<OutlookMailMessage>> GetMessageAsync(OutlookMailHeader header, CancellationToken ct = default);
}

/// <summary>A web address found in a message, written so that it can't pretend to be another one.</summary>
/// <param name="Host">The site it really goes to, in plain letters (xn--… for others).</param>
/// <param name="Address">The full address that a click opens.</param>
public sealed partial record MailLink(string Host, string Address)
{
    public const int MaxLinks = 50;
    private const int MaxAddress = 2_000;

    /// <summary>The http and https addresses of <paramref name="text"/>, each once. Every other kind of address is left out.</summary>
    public static IReadOnlyList<MailLink> Find(string? text)
    {
        List<MailLink> links = [];
        foreach (Match match in Pattern().Matches(text ?? string.Empty))
        {
            string found = match.Value.TrimEnd('.', ',', ';', ':', '!', '?', '\'', '"', ')', ']', '}', '،', '؛', '؟');
            if (found.Length > MaxAddress || !Uri.TryCreate(found, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("http" or "https") || uri.IdnHost.Length == 0)
            {
                continue;
            }

            string port = uri.IsDefaultPort ? string.Empty : $":{uri.Port}";
            string user = uri.UserInfo.Length == 0 ? string.Empty : $"{uri.UserInfo}@";
            string host = uri.HostNameType == UriHostNameType.IPv6 ? uri.Host : uri.IdnHost;
            var link = new MailLink(host, $"{uri.Scheme}://{user}{host}{port}{uri.PathAndQuery}{uri.Fragment}");
            if (!links.Contains(link))
            {
                links.Add(link);
            }

            if (links.Count == MaxLinks)
            {
                break;
            }
        }

        return links;
    }

    [GeneratedRegex(@"https?://[^\s<>""]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Pattern();
}
