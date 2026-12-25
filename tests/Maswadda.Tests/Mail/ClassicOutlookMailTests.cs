using System.Runtime.InteropServices;
using Maswadda.Application.Outlook;
using Maswadda.Infrastructure.Outlook;
using Maswadda.Tests.Calendar;
using Xunit;

namespace Maswadda.Tests.Mail;

/// <summary>Reading mail over plain objects that have no way to change anything: a write would fail the test. The real Outlook is never touched.</summary>
public sealed class ClassicOutlookMailTests
{
    private readonly FakeOutlookProgram _program = new();
    private readonly FakeMailFolder _inbox = new("Inbox", "AA");
    private readonly ClassicOutlookMail _mail;

    public ClassicOutlookMailTests()
    {
        _program.Application.Space.Mail = _inbox;
        _mail = new ClassicOutlookMail(_program.Session());
    }

    [Fact]
    public async Task Pages_ComeNewestFirst_AndCleaned()
    {
        for (int i = 0; i < 120; i++)
        {
            _inbox.Items.All.Add(new FakeMail($"{i:X4}") { Subject = $"Mail {i}\u202E\u0007\r\nBcc: x", ReceivedTime = new DateTime(2026, 12, 1).AddHours(i), UnRead = i == 119 });
        }

        _inbox.Items.All.Add(new FakeMail("FFFF") { Class = 53, ReceivedTime = new DateTime(2027, 1, 1) });
        OutlookMailPage first = (await _mail.GetPageAsync(null, "", 0, false)).Value!;
        Assert.Equal(("Inbox", 49, 50), (first.FolderName, first.Messages.Count, first.Next));
        Assert.Equal(new OutlookMailHeader("0077", "5700", "Mail 119 Bcc: x", "Sara", new DateTime(2026, 12, 5, 23, 0, 0), true), first.Messages[0]);
        Assert.False(first.Messages[1].IsUnread);
        Assert.Equal(["sort [ReceivedTime] True"], _inbox.Items.Calls);

        OutlookMailPage last = (await _mail.GetPageAsync(null, "", 100, false)).Value!;
        Assert.Equal(21, last.Messages.Count);
        Assert.Null(last.Next);
    }

    [Fact]
    public async Task Search_IsAFilterThatTheWordsCantLeave()
    {
        Assert.True((await _mail.GetPageAsync(null, "o'neil\" OR 1=1\u0000", 0, false)).IsOk);
        Assert.Equal(
            "filter @SQL=(\"urn:schemas:httpmail:subject\" LIKE '%o''neil\"\" OR 1=1%' OR \"urn:schemas:httpmail:fromname\" LIKE '%o''neil\"\" OR 1=1%')",
            _inbox.Items.Calls[0]);
        Assert.Null(ClassicOutlookMail.SearchFilter(" \u0007 "));
        Assert.True(ClassicOutlookMail.SearchFilter(new string('a', 9_000))!.Length < 500);
    }

    [Fact]
    public async Task Folders_AreTheMailFoldersOfEachMailbox_WithoutPublicOnes_AndOneBrokenMailboxHidesNoOther()
    {
        var root = new FakeMailFolder("me", "01");
        var inbox = new FakeMailFolder("Inbox", "02");
        inbox.Folders.All.Add(new FakeMailFolder("مشاريع", "03"));
        root.Folders.All.AddRange([inbox, new FakeMailFolder("Calendar", "04") { DefaultItemType = 1 }]);
        FakeList stores = _program.Application.Space.Stores;
        stores.All.AddRange([new FakeStore("5700", root), new FakeStore("5701", null), new FakeStore("5702", new FakeMailFolder("Public", "05")) { ExchangeStoreType = 2 }]);

        IReadOnlyList<OutlookMailFolder> folders = (await _mail.GetFoldersAsync()).Value!;
        Assert.Equal([new("01", "5700", "me", 0), new("02", "5700", "Inbox", 1), new("03", "5700", "مشاريع", 2)], folders);
    }

    [Fact]
    public async Task Message_IsPlainText_WithAttachmentNamesOnly()
    {
        var mail = new FakeMail("AB") { Subject = "Hello", Body = "Line 1\r\nhttps://example.com/a\u202E\u0000", ReceivedTime = new DateTime(2026, 12, 25, 9, 0, 0) };
        mail.Attachments.All.AddRange([new FakeAttachment("plan\u202Efdp.exe"), new FakeAttachment(null)]);
        _program.Application.Space.ById["AB|5700"] = mail;
        OutlookMailMessage message = (await _mail.GetMessageAsync(Header("AB"))).Value!;
        Assert.Equal("Line 1\nhttps://example.com/a", message.Body);
        Assert.Equal(["planfdp.exe", "(no name)"], message.Attachments);
        Assert.Equal(("Sara", "sara@example.com", false), (message.Sender, message.SenderAddress, message.IsCut));

        mail.Body = new string('x', ClassicOutlookMail.MaxBody + 1);
        message = (await _mail.GetMessageAsync(Header("AB"))).Value!;
        Assert.Equal((ClassicOutlookMail.MaxBody, true), (message.Body.Length, message.IsCut));
    }

    [Fact]
    public async Task AClosedOutlook_ARefusal_AndAGoneMessage_AreToldApart()
    {
        Assert.Equal(OutlookState.NotFound, (await _mail.GetMessageAsync(Header("99"))).State);
        Assert.Equal(OutlookState.NotFound, (await _mail.GetPageAsync(new OutlookMailFolder("99", "5700", "Old"), "", 0, false)).State);

        _inbox.Items.All.Add(new FakeMail("01") { SenderFailure = unchecked((int)0x80004004) });
        OutlookResult<OutlookMailPage> refused = await _mail.GetPageAsync(null, "", 0, false);
        Assert.Equal(OutlookState.Refused, refused.State);
        Assert.Contains("Programmatic Access", refused.Message, StringComparison.Ordinal);

        _program.IsRunning = false;
        int before = _program.Connections;
        Assert.Equal(OutlookState.NotRunning, (await _mail.GetPageAsync(null, "", 0, false)).State);
        Assert.Equal(OutlookState.NotRunning, (await _mail.GetFoldersAsync()).State);
        Assert.Equal(before, _program.Connections);
    }

    [Fact]
    public void Links_ShowWhereTheyReallyGo()
    {
        IReadOnlyList<MailLink> links = MailLink.Find(
            "See <https://example.com/a?b=1>, (http://bank.com@evil.test:8080/x). https://аpple.com/ https://example.com/a?b=1 javascript:alert(1) file:///C:/x ftp://x.test HTTPS://UPPER.test");
        Assert.Equal(["example.com", "evil.test", "xn--pple-43d.com", "upper.test"], links.Select(l => l.Host));
        Assert.Equal("http://bank.com@evil.test:8080/x", links[1].Address);
        Assert.Equal("https://xn--pple-43d.com/", links[2].Address);
        Assert.Equal(MailLink.MaxLinks, MailLink.Find(string.Join(' ', Enumerable.Range(0, 200).Select(i => $"https://a{i}.test"))).Count);
    }

    /// <summary>The interface has no word for a change, and the reader's own code calls none.</summary>
    [Fact]
    public void ThePort_CanOnlyRead() =>
        Assert.All(typeof(IOutlookMailPort).GetMethods(), m => Assert.StartsWith("Get", m.Name, StringComparison.Ordinal));

    private static OutlookMailHeader Header(string id) => new(id, "5700", "", "", default, false);
}

public sealed class FakeList
{
    public List<object> All { get; } = [];

    public int Count => All.Count;

    public object Item(int index) => All[index - 1];
}

public sealed class FakeStore(string id, FakeMailFolder? root)
{
    public string StoreID => id;

    public int ExchangeStoreType { get; init; }

    public FakeMailFolder GetRootFolder() => root ?? throw new COMException("offline", unchecked((int)0x8004011D));
}

public sealed class FakeMailFolder(string name, string id)
{
    public string Name => name;

    public string EntryID => id;

    public string StoreID => "5700";

    public int DefaultItemType { get; init; }

    public FakeList Folders { get; } = new();

    public FakeMails Items { get; } = new();

    public void Display()
    {
    }
}

public sealed class FakeMails
{
    public List<FakeMail> All { get; } = [];

    public List<string> Calls { get; } = [];

    public int Count => All.Count;

    public FakeMails Restrict(string filter)
    {
        Calls.Add($"filter {filter}");
        return this;
    }

    public void Sort(string property, bool descending)
    {
        Calls.Add($"sort {property} {descending}");
        All.Sort((a, b) => b.ReceivedTime.CompareTo(a.ReceivedTime));
    }

    public FakeMail Item(int index) => All[index - 1];
}

/// <summary>A message without any way to change it: every property that Outlook would let a program set is read only here.</summary>
public sealed class FakeMail(string id)
{
    public string EntryID => id;

    public int Class { get; init; } = 43;

    public string? Subject { get; init; }

    public int SenderFailure { get; init; }

    public string SenderName => SenderFailure != 0 ? throw new COMException("x", SenderFailure) : "Sara";

    public string SenderEmailAddress => "sara@example.com";

    public DateTime ReceivedTime { get; init; }

    public bool UnRead { get; init; }

    public string? Body { get; set; }

    public FakeList Attachments { get; } = new();
}

public sealed class FakeAttachment(string? name)
{
    public string FileName => name ?? throw new COMException("x", unchecked((int)0x80004005));
}
