using Maswadda.App.Elements;
using Maswadda.App.ViewModels;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Elements;
using Maswadda.Application.Mcp.Tools;
using Maswadda.Application.Outlook;
using Maswadda.Application.Ports;
using Maswadda.Domain.Entities;
using Maswadda.Domain.Enums;
using Maswadda.Domain.ValueObjects;
using Maswadda.Tests.TestDoubles;
using Xunit;

namespace Maswadda.Tests.Mail;

/// <summary>The Mail card on a real board (SQLite in a temp folder), with a fake Outlook.</summary>
public sealed class MailCardTests : IAsyncLifetime
{
    private const string Body = "Private words\nhttps://example.com/offer";
    private readonly FakeDateTimeProvider _clock = new(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero));
    private readonly InMemorySettingsService _settings = new();
    private readonly FakeMailPort _outlook = new();
    private ElementBoardHarness _harness = null!;
    private MailElementViewModel _card = null!;

    public async Task InitializeAsync()
    {
        _harness = await ElementBoardHarness.CreateAsync((_, _) => new DictionaryServiceProvider()
            .Add<IDateTimeProvider>(_clock).Add<ISettingsService>(_settings).Add<IOutlookMailPort>(_outlook));
        await _harness.OpenPadAsync(id => CanvasItem.Create(id, CanvasItemType.Mail, "Mail", CanvasRect.Create(0, 0, 400, 460), StorageMode.Inline, _clock.UtcNow, textContent: new MailElementCore().Save()));
        _card = Assert.IsType<MailElementViewModel>(_harness.Board.Items.Single());
    }

    public async Task DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task Outlook_IsAskedOnlyWithTheSetting_AndOnlyAfterAClick()
    {
        Assert.True(_card.IsOff);
        await Run(_card.ShowMailCommand);
        await TurnOnAsync();
        Assert.True(_card.IsWaiting);
        Assert.Empty(_outlook.Calls);

        _outlook.State = OutlookState.NotRunning;
        await Run(_card.ShowMailCommand);
        Assert.Equal("Outlook is closed.", _card.Notice);
        Assert.True(_card.CanOpenOutlook);
        _outlook.State = OutlookState.Ok;
        await Run(_card.OpenOutlookCommand);
        Assert.Equal(["page Inbox '' 0 False", "page Inbox '' 0 True", "folders"], _outlook.Calls);
        Assert.Equal(["First", "Second"], _card.Messages.Select(m => m.Subject));
        Assert.Equal(["Inbox", "me", "   Projects"], _card.Folders.Select(f => f.Label));
    }

    [Fact]
    public async Task Pages_Search_AndFolderChoice()
    {
        await TurnOnAsync();
        _outlook.Next = 50;
        await Run(_card.ShowMailCommand);
        Assert.True(_card.HasMore);
        _outlook.Next = null;
        _outlook.Headers = [_outlook.Headers[1], Header("03", "Third")];
        await Run(_card.MoreCommand);
        Assert.Equal(["First", "Second", "Third"], _card.Messages.Select(m => m.Subject));
        Assert.False(_card.HasMore);

        _outlook.Headers = [];
        _card.Search = " offer ";
        await Run(_card.ShowMailCommand);
        Assert.True(_card.IsEmpty);
        Assert.Equal("No subject or sender with \"offer\".", _card.EmptyText);

        _card.Folder = _card.Folders[2];
        await WaitAsync(() => _outlook.Calls[^1] == "page Projects 'offer' 0 False");
        MailElementCore stored = MailElementCore.Load((await _harness.Items.GetByIdAsync(_card.Id))!.TextContent);
        Assert.Equal(("0A", "5700", "Projects"), (stored.Data.FolderId, stored.Data.StoreId, stored.Data.FolderName));
    }

    [Fact]
    public async Task Mail_StaysOutOfTheStoredCard_Search_Copies_Ai_AndMcp()
    {
        await OpenFirstAsync();
        Assert.Equal((Body, "Sara <sara@example.com>"), (_card.Message!.Body, _card.Message.From));
        _card.Folder = _card.Folders[2];
        await WaitAsync(() => _outlook.Calls[^1].StartsWith("page Projects", StringComparison.Ordinal));
        await OpenFirstAsync();

        CanvasItem stored = (await _harness.Items.GetByIdAsync(_card.Id))!;
        Assert.Null(_card.AiContextText);
        Assert.Equal("Mail", _card.SearchText);
        Assert.Equal(string.Empty, _card.ToPlainText());
        string everything = string.Join('\n', stored.TextContent, stored.Title, _card.ToMarkdown(), new ElementPlainTextPort(ElementRegistry.Default).PlainTextOf(stored), DefaultCardPlainTextProvider.Instance.GetPlainText(stored));
        Assert.DoesNotContain("Private", everything, StringComparison.Ordinal);
        Assert.DoesNotContain("First", everything, StringComparison.Ordinal);
        Assert.Null(CardView.From(stored).Text);
    }

    [Fact]
    public async Task ARefusal_IsShown_AndTurningTheSettingOff_DropsEverything()
    {
        await OpenFirstAsync();
        _outlook.State = OutlookState.Refused;
        await Run(_card.OpenMessageCommand, _card.Messages[1]);
        Assert.Contains("did not allow", _card.Notice, StringComparison.Ordinal);
        Assert.Equal(2, _card.Messages.Count);

        await _settings.SaveAsync(_settings.Current with { ShowOutlookMail = false });
        Assert.Empty(_card.Messages);
        Assert.Null(_card.Message);
        Assert.True(_card.IsOff);
        Assert.False(_card.IsShown);
    }

    [Fact]
    public async Task Links_OpenOnlyByAClick()
    {
        List<string> opened = [];
        _card.OpenAddress = opened.Add;
        await OpenFirstAsync();
        MailLink link = Assert.Single(_card.Message!.Links);
        Assert.Empty(opened);
        _card.OpenLinkCommand.Execute(link);
        Assert.Equal(["https://example.com/offer"], opened);
    }

    [Fact]
    public async Task ANote_ATask_AndAReminder_CopyWhatIsShown()
    {
        await OpenFirstAsync();
        await Run(_card.MakeNoteCommand);
        await Run(_card.MakeTaskCommand);
        await Run(_card.MakeReminderCommand);
        CanvasItem[] made = [.. (await _harness.Items.GetByBoardIdAsync(_card.BoardId)).Where(i => i.Id != _card.Id)];
        Assert.Equal(3, made.Length);
        Assert.All(made, m => Assert.Equal("First", m.Title));
        Assert.All(made.Where(m => m.ItemType == CanvasItemType.Text), m => Assert.Equal($"First\n\n{Body}", m.TextContent));
        Assert.Single(made, m => m.IsTask);
        CanvasItem reminder = Assert.Single(made, m => m.ItemType == CanvasItemType.Reminder);
        Assert.Equal($"First\n{Body}", ReminderElementCore.Load(reminder.TextContent!, _clock).Text);
        Assert.DoesNotContain(_outlook.Calls, c => c is not ("folders" or "message 01") && !c.StartsWith("page", StringComparison.Ordinal));
    }

    [Fact]
    public void StoredFolder_WithStrangeIds_IsTheInbox()
    {
        Assert.Null(MailElementCore.Load("""{"folderId":"../x","storeId":"AA","folderName":"n"}""").Data.FolderId);
        Assert.Null(MailElementCore.Load("{broken").Data.FolderId);
        Assert.Equal("n", MailElementCore.Load("""{"folderId":"0A","storeId":"AA","folderName":"n\u202E"}""").Data.FolderName);
    }

    private static OutlookMailHeader Header(string id, string subject) => new(id, "5700", subject, "Sara", new DateTime(2026, 12, 25, 9, 0, 0), true);

    private Task TurnOnAsync() => _settings.SaveAsync(_settings.Current with { ShowOutlookMail = true });

    private async Task OpenFirstAsync()
    {
        await TurnOnAsync();
        await Run(_card.ShowMailCommand);
        await Run(_card.OpenMessageCommand, _card.Messages[0]);
        Assert.True(_card.HasMessage);
    }

    private static Task Run(System.Windows.Input.ICommand command, object? parameter = null) => command switch
    {
        AsyncRelayCommand run => run.ExecuteAsync(parameter),
        _ => throw new InvalidOperationException()
    };

    private static async Task WaitAsync(Func<bool> done)
    {
        for (int i = 0; i < 200 && !done(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(done());
        await Task.Delay(30);
    }

    private sealed class FakeMailPort : IOutlookMailPort
    {
        public List<string> Calls { get; } = [];

        public OutlookState State { get; set; } = OutlookState.Ok;

        public int? Next { get; set; }

        public IReadOnlyList<OutlookMailHeader> Headers { get; set; } = [Header("01", "First"), Header("02", "Second")];

        public Task<OutlookResult<IReadOnlyList<OutlookMailFolder>>> GetFoldersAsync(CancellationToken ct = default)
        {
            Calls.Add("folders");
            return Answer<IReadOnlyList<OutlookMailFolder>>([new("01", "5700", "me"), new("0A", "5700", "Projects", 1)]);
        }

        public Task<OutlookResult<OutlookMailPage>> GetPageAsync(OutlookMailFolder? folder, string search, int start, bool mayStart, CancellationToken ct = default)
        {
            Calls.Add($"page {folder?.Name ?? "Inbox"} '{search}' {start} {mayStart}");
            return Answer(new OutlookMailPage("Inbox", Headers, Next));
        }

        public Task<OutlookResult<OutlookMailMessage>> GetMessageAsync(OutlookMailHeader header, CancellationToken ct = default)
        {
            Calls.Add($"message {header.EntryId}");
            return Answer(new OutlookMailMessage(header.Subject, "Sara", "sara@example.com", header.Received, Body, false, []));
        }

        private Task<OutlookResult<T>> Answer<T>(T value) => Task.FromResult(State == OutlookState.Ok ? new OutlookResult<T>(State, value) : new OutlookResult<T>(State));
    }
}
