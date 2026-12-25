using System.Runtime.InteropServices;
using Maswadda.Application.Calendar;
using Maswadda.Application.Outlook;

namespace Maswadda.Infrastructure.Outlook;

/// <summary>
/// Reads mail of classic Outlook. It only reads properties: it never sets one, opens a message window, or calls Save, Send,
/// Move or Delete, so a message stays unread. It takes the plain-text body, never the HTML one, so nothing is loaded from
/// the web. The sender and the body are guarded by Outlook, which may ask the user first.
/// </summary>
public sealed class ClassicOutlookMail : IOutlookMailPort
{
    public const int PageSize = 50;
    public const int MaxBody = 200_000;
    public const int MaxSearch = 100;

    private const int Inbox = 6;
    private const int MailItems = 0;
    private const int MailClass = 43;
    private const int PublicFolders = 2;
    private const int MaxFolders = 500;
    private const int MaxDepth = 8;
    private const int MaxAttachments = 100;
    private const int MaxLine = 500;

    /// <summary>Long, because Outlook's security question waits for the user.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(90);

    private readonly OutlookSession _outlook;

    public ClassicOutlookMail(OutlookSession outlook)
    {
        _outlook = outlook ?? throw new ArgumentNullException(nameof(outlook));
    }

    public Task<OutlookResult<IReadOnlyList<OutlookMailFolder>>> GetFoldersAsync(CancellationToken ct = default) =>
        _outlook.RunAsync<IReadOnlyList<OutlookMailFolder>>(false, Limit, (program, scope, _) => Folders(program, scope), ct);

    public Task<OutlookResult<OutlookMailPage>> GetPageAsync(OutlookMailFolder? folder, string search, int start, bool mayStart, CancellationToken ct = default) =>
        _outlook.RunAsync<OutlookMailPage>(mayStart, Limit, (program, scope, started) => Page(program, scope, started, folder, search, Math.Max(0, start)), ct);

    public Task<OutlookResult<OutlookMailMessage>> GetMessageAsync(OutlookMailHeader header, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(header);
        return _outlook.RunAsync<OutlookMailMessage>(false, Limit, (program, scope, _) => Message(program, scope, header), ct);
    }

    /// <summary>
    /// Outlook's search words for the subject and the sender. Quotes are doubled, so the text can't change the
    /// question; a % finds anything, as in Outlook.
    /// </summary>
    public static string? SearchFilter(string? search)
    {
        string words = OutsideText.Clean(search, MaxSearch);
        if (words.Length == 0)
        {
            return null;
        }

        words = words.Replace("'", "''", StringComparison.Ordinal).Replace("\"", "\"\"", StringComparison.Ordinal);
        return $"@SQL=(\"urn:schemas:httpmail:subject\" LIKE '%{words}%' OR \"urn:schemas:httpmail:fromname\" LIKE '%{words}%')";
    }

    private static List<OutlookMailFolder> Folders(dynamic program, OutlookScope scope)
    {
        dynamic space = scope.Keep(program.GetNamespace("MAPI"));
        dynamic stores = scope.Keep(space.Stores);
        List<OutlookMailFolder> found = [];
        int count = stores.Count;
        for (int i = 1; i <= count && found.Count < MaxFolders; i++)
        {
            try
            {
                dynamic store = scope.Keep(stores.Item(i));
                if ((int)store.ExchangeStoreType != PublicFolders)
                {
                    AddFolder(scope.Keep(store.GetRootFolder()), (string)store.StoreID, 0, found);
                }
            }
            catch (COMException ex) when (!OutlookSession.IsRefusal(ex) && !OutlookSession.IsBusy(ex))
            {
                // One mailbox is offline or closed: show the others.
            }
        }

        return found;
    }

    private static void AddFolder(dynamic folder, string storeId, int depth, List<OutlookMailFolder> found)
    {
        found.Add(new OutlookMailFolder((string)folder.EntryID, storeId, OutsideText.Clean((string?)folder.Name, MaxLine), depth));
        if (depth == MaxDepth)
        {
            return;
        }

        object children = folder.Folders;
        try
        {
            int count = ((dynamic)children).Count;
            for (int i = 1; i <= count && found.Count < MaxFolders; i++)
            {
                object child = ((dynamic)children).Item(i);
                try
                {
                    if ((int)((dynamic)child).DefaultItemType == MailItems)
                    {
                        AddFolder(child, storeId, depth + 1, found);
                    }
                }
                finally
                {
                    OutlookScope.Release(child);
                }
            }
        }
        finally
        {
            OutlookScope.Release(children);
        }
    }

    private static OutlookMailPage Page(dynamic program, OutlookScope scope, bool started, OutlookMailFolder? choice, string search, int start)
    {
        dynamic space = scope.Keep(program.GetNamespace("MAPI"));
        dynamic folder = scope.Keep(choice is null ? space.GetDefaultFolder(Inbox) : ById(() => space.GetFolderFromID(choice.EntryId, choice.StoreId)));
        if (started)
        {
            // The user asked to open Outlook: without a window it would close again after this call.
            folder.Display();
        }

        dynamic items = scope.Keep(folder.Items);
        if (SearchFilter(search) is { } filter)
        {
            items = scope.Keep(items.Restrict(filter));
        }

        items.Sort("[ReceivedTime]", true);
        string storeId = folder.StoreID;
        int count = items.Count;
        int end = (int)Math.Min(count, (long)start + PageSize);
        List<OutlookMailHeader> messages = [];
        for (int i = start + 1; i <= end; i++)
        {
            object item = items.Item(i);
            try
            {
                dynamic mail = item;
                if ((int)mail.Class == MailClass)
                {
                    messages.Add(new OutlookMailHeader(
                        (string)mail.EntryID, storeId, OutsideText.Clean((string?)mail.Subject, MaxLine), OutsideText.Clean((string?)mail.SenderName, MaxLine),
                        (DateTime)mail.ReceivedTime, (bool)mail.UnRead));
                }
            }
            finally
            {
                OutlookScope.Release(item);
            }
        }

        return new OutlookMailPage(OutsideText.Clean((string?)folder.Name, MaxLine), messages, end < count ? end : null);
    }

    private static OutlookMailMessage Message(dynamic program, OutlookScope scope, OutlookMailHeader header)
    {
        dynamic space = scope.Keep(program.GetNamespace("MAPI"));
        dynamic mail = scope.Keep(ById(() => space.GetItemFromID(header.EntryId, header.StoreId)));
        string body = (string?)mail.Body ?? string.Empty;
        dynamic attachments = scope.Keep(mail.Attachments);
        List<string> names = [];
        int count = Math.Min((int)attachments.Count, MaxAttachments);
        for (int i = 1; i <= count; i++)
        {
            names.Add(FileName(scope.Keep(attachments.Item(i))));
        }

        return new OutlookMailMessage(
            OutsideText.Clean((string?)mail.Subject, MaxLine), OutsideText.Clean((string?)mail.SenderName, MaxLine), OutsideText.Clean((string?)mail.SenderEmailAddress, MaxLine),
            (DateTime)mail.ReceivedTime, OutsideText.Clean(body, MaxBody, keepLines: true), body.Length > MaxBody, names);
    }

    /// <summary>Some kinds of attachment have no file name, and Outlook answers the question for it with an error.</summary>
    private static string FileName(dynamic attachment)
    {
        string name = string.Empty;
        try
        {
            name = OutsideText.Clean((string?)attachment.FileName, MaxLine);
        }
        catch (COMException ex) when (!OutlookSession.IsRefusal(ex) && !OutlookSession.IsBusy(ex))
        {
        }

        return name.Length == 0 ? "(no name)" : name;
    }

    private static object ById(Func<object> open)
    {
        try
        {
            return open();
        }
        catch (COMException ex) when (!OutlookSession.IsRefusal(ex) && !OutlookSession.IsBusy(ex))
        {
            throw new KeyNotFoundException("Outlook does not know this id.", ex);
        }
    }
}
